namespace UniversalPOS.App.ViewModels;

/// <summary>An entry of a picker. <see cref="Guid.Empty"/> stands for "nothing chosen"; its title says what to choose.</summary>
public sealed record Option(Guid Id, string Title)
{
    public static Option None(string title) => new(Guid.Empty, title);

    public Guid? IdOrNull => Id == Guid.Empty ? null : Id;

    public override string ToString() => Title;
}
