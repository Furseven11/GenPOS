using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UniversalPOS.Application.Backup;

namespace UniversalPOS.Infrastructure.Sqlite.Backup;

/// <summary>
/// The backup file's outer layer (docs/SPRINT-09.md §Format): <c>TMBAK</c> + version byte, a small clear header with the
/// key-derivation salt and iteration count, then the content in AES-256-GCM chunks. The key is PBKDF2-SHA256 of the
/// passphrase. Each chunk's nonce is a random file prefix + the chunk index, and its tag covers the header, the index and a
/// "last chunk" flag, so a swapped, missing, cut or changed chunk fails to open. Nothing about the business is in clear.
/// </summary>
internal static class BackupCrypto
{
    public const int FormatVersion = 1;
    public const int DefaultIterations = 310_000;
    public const int MinIterations = 10_000;
    public const int MaxIterations = 5_000_000;
    public const int ChunkSize = 1024 * 1024;
    public const int TagSize = 16;
    private const int SaltSize = 16;
    private const int NoncePrefixSize = 8;
    private static readonly byte[] Magic = "TMBAK"u8.ToArray();

    internal sealed record Header(int V, string Kdf, int Iter, string Salt, string Nonce, int Chunk);

    /// <summary>Writes the clear header and returns a stream that encrypts everything written to it. Dispose (or FinishAsync) seals the file.</summary>
    public static async Task<EncryptingStream> BeginWriteAsync(Stream output, string passphrase, int iterations, CancellationToken ct)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var noncePrefix = RandomNumberGenerator.GetBytes(NoncePrefixSize);
        var header = new Header(FormatVersion, "pbkdf2-sha256", iterations, Convert.ToBase64String(salt), Convert.ToBase64String(noncePrefix), ChunkSize);
        var json = JsonSerializer.SerializeToUtf8Bytes(header);
        var headerBytes = new byte[Magic.Length + 1 + 2 + json.Length];
        Magic.CopyTo(headerBytes, 0);
        headerBytes[Magic.Length] = FormatVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(headerBytes.AsSpan(Magic.Length + 1), checked((ushort)json.Length));
        json.CopyTo(headerBytes, Magic.Length + 3);
        await output.WriteAsync(headerBytes, ct);
        var key = DeriveKey(passphrase, salt, iterations);
        return new EncryptingStream(output, key, noncePrefix, headerBytes);
    }

    /// <summary>Reads the clear header and returns a stream that yields the decrypted content.</summary>
    public static async Task<DecryptingStream> BeginReadAsync(Stream input, string passphrase, CancellationToken ct)
    {
        var fixedPart = new byte[Magic.Length + 3];
        if (await ReadFullyAsync(input, fixedPart, ct) != fixedPart.Length || !fixedPart.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new BackupPassphraseException("This is not a TindahanMate backup file.");
        }

        if (fixedPart[Magic.Length] > FormatVersion)
        {
            throw new BackupPassphraseException("This backup file was made by a newer version of the app. Update this app first.");
        }

        var length = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(Magic.Length + 1));
        var json = new byte[length];
        if (await ReadFullyAsync(input, json, ct) != length)
        {
            throw new BackupPassphraseException("The backup file is damaged (cut short).");
        }

        Header header;
        try
        {
            header = JsonSerializer.Deserialize<Header>(json) ?? throw new JsonException();
        }
        catch (JsonException ex)
        {
            throw new BackupPassphraseException("The backup file is damaged.", ex);
        }

        if (header.Kdf != "pbkdf2-sha256" || header.Iter is < MinIterations or > MaxIterations || header.Chunk is <= 0 or > 16 * ChunkSize)
        {
            throw new BackupPassphraseException("The backup file is damaged or uses an unknown format.");
        }

        var salt = Convert.FromBase64String(header.Salt);
        var prefix = Convert.FromBase64String(header.Nonce);
        if (prefix.Length != NoncePrefixSize)
        {
            throw new BackupPassphraseException("The backup file is damaged.");
        }

        var headerBytes = new byte[fixedPart.Length + json.Length];
        fixedPart.CopyTo(headerBytes, 0);
        json.CopyTo(headerBytes, fixedPart.Length);
        return new DecryptingStream(input, DeriveKey(passphrase, salt, header.Iter), prefix, headerBytes, header.Chunk);
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, 32);

    internal static byte[] Nonce(byte[] prefix, long index)
    {
        var nonce = new byte[12];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixSize), checked((uint)index));
        return nonce;
    }

    internal static byte[] Aad(byte[] header, long index, bool final)
    {
        var aad = new byte[header.Length + 9];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteInt64LittleEndian(aad.AsSpan(header.Length), index);
        aad[^1] = final ? (byte)1 : (byte)0;
        return aad;
    }

    internal static async Task<int> ReadFullyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[total..], ct);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }
}

/// <summary>Write-only: buffers one chunk, encrypts it when the next byte arrives, and writes the last chunk on <see cref="FinishAsync"/>.</summary>
internal sealed class EncryptingStream(Stream output, byte[] key, byte[] noncePrefix, byte[] header) : Stream
{
    private readonly AesGcm _aes = new(key, BackupCrypto.TagSize);
    private readonly byte[] _buffer = new byte[BackupCrypto.ChunkSize];
    private int _count;
    private long _index;
    private bool _finished;
    private long _position;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_finished;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        while (buffer.Length > 0)
        {
            if (_count == _buffer.Length)
            {
                WriteChunk(final: false);
            }

            var n = Math.Min(buffer.Length, _buffer.Length - _count);
            buffer[..n].CopyTo(_buffer.AsSpan(_count));
            _count += n;
            _position += n;
            buffer = buffer[n..];
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    /// <summary>Writes the last chunk. Without it the file can't be opened (a cut file is detected).</summary>
    public async Task FinishAsync(CancellationToken cancellationToken = default)
    {
        if (_finished)
        {
            return;
        }

        WriteChunk(final: true);
        _finished = true;
        await output.FlushAsync(cancellationToken);
    }

    private void WriteChunk(bool final)
    {
        var lengthAndFlag = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(lengthAndFlag, (uint)_count);
        lengthAndFlag[4] = final ? (byte)1 : (byte)0;
        var cipher = new byte[_count];
        var tag = new byte[BackupCrypto.TagSize];
        _aes.Encrypt(BackupCrypto.Nonce(noncePrefix, _index), _buffer.AsSpan(0, _count), cipher, tag, BackupCrypto.Aad(header, _index, final));
        output.Write(lengthAndFlag);
        output.Write(cipher);
        output.Write(tag);
        _index++;
        _count = 0;
    }

    public override void Flush()
    {
        // Data is written chunk by chunk; the last chunk is written by FinishAsync.
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }

        base.Dispose(disposing);
    }
}

/// <summary>Read-only: decrypts and checks chunk after chunk. A wrong passphrase or any change to the file throws <see cref="BackupPassphraseException"/>.</summary>
internal sealed class DecryptingStream(Stream input, byte[] key, byte[] noncePrefix, byte[] header, int chunkSize) : Stream
{
    private readonly AesGcm _aes = new(key, BackupCrypto.TagSize);
    private byte[] _plain = [];
    private int _offset;
    private long _index;
    private bool _sawFinal;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (_offset == _plain.Length)
        {
            if (_sawFinal)
            {
                return 0;
            }

            await ReadChunkAsync(cancellationToken);
        }

        var n = Math.Min(buffer.Length, _plain.Length - _offset);
        _plain.AsMemory(_offset, n).CopyTo(buffer);
        _offset += n;
        return n;
    }

    private async Task ReadChunkAsync(CancellationToken ct)
    {
        var lengthAndFlag = new byte[5];
        if (await BackupCrypto.ReadFullyAsync(input, lengthAndFlag, ct) != 5)
        {
            throw new BackupPassphraseException("The backup file is damaged (cut short). Copy it again from the device that made it.");
        }

        var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(lengthAndFlag);
        var final = lengthAndFlag[4] == 1;
        if (length < 0 || length > chunkSize || lengthAndFlag[4] > 1)
        {
            throw new BackupPassphraseException("The backup file is damaged.");
        }

        var cipher = new byte[length];
        var tag = new byte[BackupCrypto.TagSize];
        if (await BackupCrypto.ReadFullyAsync(input, cipher, ct) != length || await BackupCrypto.ReadFullyAsync(input, tag, ct) != tag.Length)
        {
            throw new BackupPassphraseException("The backup file is damaged (cut short). Copy it again from the device that made it.");
        }

        var plain = new byte[length];
        try
        {
            _aes.Decrypt(BackupCrypto.Nonce(noncePrefix, _index), cipher, tag, plain, BackupCrypto.Aad(header, _index, final));
        }
        catch (CryptographicException ex)
        {
            throw new BackupPassphraseException(_index == 0
                ? "Wrong passphrase, or the file is damaged."
                : "The backup file is damaged. Copy it again from the device that made it.", ex);
        }

        if (final && await BackupCrypto.ReadFullyAsync(input, new byte[1], ct) != 0)
        {
            throw new BackupPassphraseException("The backup file is damaged (extra data at the end).");
        }

        _index++;
        _sawFinal = final;
        _plain = plain;
        _offset = 0;
    }

    public override void Flush()
    {
        // Read-only.
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aes.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }

        base.Dispose(disposing);
    }
}
