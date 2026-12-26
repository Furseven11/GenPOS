namespace UniversalPOS.App.Beta;

/// <summary>The orange line on every Beta screen: nobody should sell to a real customer in this app.</summary>
public sealed class BetaStrip : Label
{
    public BetaStrip()
    {
        var resources = Microsoft.Maui.Controls.Application.Current!.Resources;
        Text = "BETA: for testing only, not for real sales";
        FontFamily = "InterBold";
        FontSize = 12;
        Padding = new Thickness(12, 3);
        BackgroundColor = (Color)resources["Accent"];
        TextColor = (Color)resources["Heading"];
        HorizontalTextAlignment = TextAlignment.Center;
        LineBreakMode = LineBreakMode.TailTruncation;
    }
}
