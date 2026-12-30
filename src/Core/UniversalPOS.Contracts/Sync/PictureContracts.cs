namespace UniversalPOS.Contracts.Sync;

// Sprint 41: product pictures the owner chose on the portal. The server only passes them on; the devices keep them.

/// <summary>One picture of one product. The hash is the SHA-256 of the file, so a picture can't be swapped for another on the way.</summary>
public sealed record PictureKey(Guid ProductId, string Hash);

/// <param name="Hash">Null: the owner took the picture away.</param>
public sealed record PictureChange(Guid ProductId, string? Hash);

/// <summary>Body of <c>POST /api/sync/pictures</c>, signed like an upload.</summary>
/// <param name="After">The place in the server's list this device has reached.</param>
/// <param name="Have">Pictures this device has now and has not reported yet.</param>
/// <param name="Need">Pictures this device still waits for.</param>
/// <param name="Sent">How many pictures it has just put on the server for the others.</param>
public sealed record PictureSyncRequest(long After, IReadOnlyList<PictureKey> Have, IReadOnlyList<PictureKey> Need, int Sent = 0)
{
    public const int MaxKeys = 500;
}

/// <param name="Ready">Of what the device needs: on the server now.</param>
/// <param name="Gone">Of what the device needs: replaced or taken away meanwhile, no longer to wait for.</param>
/// <param name="Wanted">Pictures this device has and the server doesn't, which somebody waits for.</param>
public sealed record PictureSyncResponse(long Cursor, bool HasMore, IReadOnlyList<PictureChange> Changes, IReadOnlyList<PictureKey> Ready,
    IReadOnlyList<PictureKey> Gone, IReadOnlyList<PictureKey> Wanted);
