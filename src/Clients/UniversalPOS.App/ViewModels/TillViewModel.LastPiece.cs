using Microsoft.Extensions.DependencyInjection;
using UniversalPOS.Application.Sales;

namespace UniversalPOS.App.ViewModels;

/// <summary>Last-piece check while items are punched (docs/SPRINT-21.md). On the side: punching never waits for it; paying asks again.</summary>
public sealed partial class TillViewModel
{
    /// <summary>A few quick taps are one question.</summary>
    private static readonly TimeSpan WatchDelay = TimeSpan.FromMilliseconds(250);

    private int _watch;

    /// <param name="cart">Null when the cart was emptied: the other tills can have what this one held.</param>
    private async Task WatchLastPiecesAsync(PricedCart? cart)
    {
        var mine = ++_watch;
        await Task.Delay(WatchDelay);
        if (mine != _watch)
        {
            return;
        }

        var storeOrder = _storeOrderId;
        var outcome = await Runner.RunQuietlyAsync(sp => sp.GetRequiredService<LastPieceCheck>().WatchCartAsync(cart, default, storeOrder));
        if (mine != _watch || cart is null || outcome is not { Notes.Count: > 0 } || Priced is not { } shown)
        {
            return;
        }

        var notes = outcome.Notes.ToDictionary(n => n.ProductId, n => n.Text);
        var marked = shown with
        {
            Lines = shown.Lines.Select(l => notes.TryGetValue(l.ProductId, out var text) ? l with { StockWarning = text } : l).ToList(),
        };
        Priced = marked;
        var selected = Selected?.Index;
        for (var i = 0; i < Lines.Count && i < marked.Lines.Count; i++)
        {
            if (notes.ContainsKey(marked.Lines[i].ProductId))
            {
                Lines[i] = new CartLineRow(marked.Lines[i], i == selected, LineNote(i));
                if (i == selected)
                {
                    Selected = Lines[i];
                }
            }
        }

        if (_fastMode)
        {
            ShowFastLines(marked);
        }
    }
}
