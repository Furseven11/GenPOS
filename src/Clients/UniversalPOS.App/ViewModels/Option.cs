namespace UniversalPOS.App.ViewModels;

/// <summary>An entry of a picker. <see cref="Guid.Empty"/> stands for "none".</summary>
public sealed record Option(Guid Id, string Title)
{
    public static Option None(string title = "(none)") => new(Guid.Empty, title);

    public Guid? IdOrNull => Id == Guid.Empty ? null : Id;

    public override string ToString() => Title;
}
