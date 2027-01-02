using UniversalPOS.Application.Reports;

namespace UniversalPOS.App.Controls;

/// <summary>"Paid", "Partly paid", "Not paid" or "Not recorded" of a delivery (docs/SPRINT-54.md), in the colour of the same badge on the portal.</summary>
public sealed class PaidBadge : ContentView
{
    public static readonly BindableProperty PaidProperty =
        BindableProperty.Create(nameof(Paid), typeof(DeliveryPaid?), typeof(PaidBadge), propertyChanged: (b, _, _) => ((PaidBadge)b).Draw());

    public DeliveryPaid? Paid
    {
        get => (DeliveryPaid?)GetValue(PaidProperty);
        set => SetValue(PaidProperty, value);
    }

    private static T Find<T>(string key) => (T)Microsoft.Maui.Controls.Application.Current!.Resources[key];

    private void Draw()
    {
        if (Paid is not { } paid)
        {
            Content = null;
            return;
        }

        var (back, text) = paid switch
        {
            DeliveryPaid.Paid => ("SuccessSoft", "SuccessText"),
            DeliveryPaid.Partly => ("WarningSoft", "WarningText"),
            DeliveryPaid.NotPaid => ("DangerSoft", "Danger"),
            _ => ("SoftBackground", "Muted"),
        };
        Content = new Border
        {
            Style = Find<Style>("Badge"),
            BackgroundColor = Find<Color>(back),
            Content = new Label { Text = DeliveryReport.Text(paid), Style = Find<Style>("BadgeText"), TextColor = Find<Color>(text), LineBreakMode = LineBreakMode.NoWrap },
        };
    }
}
