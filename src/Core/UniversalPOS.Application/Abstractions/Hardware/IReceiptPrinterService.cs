namespace UniversalPOS.Application.Abstractions.Hardware;

public interface IReceiptPrinterService
{
    Task<PrinterStatus> GetStatusAsync(CancellationToken cancellationToken = default);

    Task PrintReceiptAsync(ReceiptDocument receipt, CancellationToken cancellationToken = default);

    Task PrintTestPageAsync(CancellationToken cancellationToken = default);

    Task OpenCashDrawerAsync(CancellationToken cancellationToken = default);
}

public enum PrinterState
{
    Ready = 1,
    OutOfPaper = 2,
    CoverOpen = 3,
    Offline = 4,
    Error = 5,
    NotConfigured = 6,
}

public sealed record PrinterStatus(PrinterState State, string? Message = null)
{
    public bool IsReady => State == PrinterState.Ready;
}

public enum PaperWidth
{
    Mm58 = 58,
    Mm80 = 80,
}

public enum ReceiptAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
}

/// <summary>Device-neutral receipt model rendered by each printer implementation.</summary>
public sealed record ReceiptDocument(PaperWidth PaperWidth, IReadOnlyList<ReceiptLine> Lines, bool Cut = true);

public abstract record ReceiptLine;

public sealed record ReceiptTextLine(string Text, ReceiptAlignment Alignment = ReceiptAlignment.Left, bool Bold = false, bool DoubleSize = false)
    : ReceiptLine;

public sealed record ReceiptColumnsLine(string Left, string Right, bool Bold = false) : ReceiptLine;

public sealed record ReceiptSeparatorLine(char Character = '-') : ReceiptLine;

public sealed record ReceiptQrLine(string Data) : ReceiptLine;

public sealed record ReceiptBarcodeLine(string Data, string Symbology = "CODE128") : ReceiptLine;

public sealed record ReceiptFeedLine(int Lines = 1) : ReceiptLine;
