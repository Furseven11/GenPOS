using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace UniversalPOS.App.Services;

/// <summary>Scans one barcode or QR code with the device camera (phones and tablets without a built-in scanner).</summary>
public interface ICameraScanner
{
    /// <summary>True where the camera can scan (Android with a camera). Windows uses a USB/keyboard scanner instead.</summary>
    bool IsSupported { get; }

    /// <summary>Opens the camera; returns the first code read, or null when the user closes it.</summary>
    Task<string?> ScanAsync(string title);
}

public sealed class CameraScanner : ICameraScanner
{
    /// <summary>1 while a camera screen is open, so a double tap cannot open two cameras (or add an item twice).</summary>
    private int _open;

    public bool IsSupported =>
        DeviceInfo.Current.Platform == Microsoft.Maui.Devices.DevicePlatform.Android && BarcodeScanning.IsSupported;

    public async Task<string?> ScanAsync(string title)
    {
        if (!IsSupported)
        {
            throw new UniversalPOS.Application.Common.ValidationException("This device cannot scan with its camera. Use a scanner or type the code.");
        }

        if (Interlocked.Exchange(ref _open, 1) == 1)
        {
            return null;
        }

        try
        {
            var status = await MainThread.InvokeOnMainThreadAsync(
                Microsoft.Maui.ApplicationModel.Permissions.RequestAsync<Microsoft.Maui.ApplicationModel.Permissions.Camera>);
            if (status != PermissionStatus.Granted)
            {
                throw new UniversalPOS.Application.Common.ValidationException(
                    "The app may not use the camera. To scan with it, allow Camera for TindahanMate in the phone's Settings › Apps. "
                    + "You can still scan with a barcode scanner or type the code.");
            }

            var page = new CameraScanPage(title);
            await MainThread.InvokeOnMainThreadAsync(() => Shell.Current.Navigation.PushModalAsync(page, animated: false));
            return await page.Result;
        }
        finally
        {
            Interlocked.Exchange(ref _open, 0);
        }
    }
}

/// <summary>
/// Full-screen camera view with an aiming frame, a torch switch and Cancel; closes on the first code read, so one scan
/// gives one code. The camera stops when the screen closes, on Back, and when the app goes to the background.
/// </summary>
internal sealed class CameraScanPage : ContentPage
{
    private readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CameraBarcodeReaderView _reader;
    private int _closing;

    public CameraScanPage(string title)
    {
        Title = title;
        BackgroundColor = Colors.Black;
        _reader = new CameraBarcodeReaderView
        {
            Options = new BarcodeReaderOptions
            {
                Formats = BarcodeFormats.OneDimensional | BarcodeFormat.QrCode,
                AutoRotate = true,
                Multiple = false,
                TryHarder = true,
            },
            IsDetecting = true,
        };
        _reader.BarcodesDetected += OnDetected;

        var frame = new Border
        {
            Stroke = Colors.White,
            StrokeThickness = 3,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            WidthRequest = 280,
            HeightRequest = 170,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true,
        };

        var hint = new Label
        {
            Text = title + "\nHold the barcode inside the frame. It scans by itself.",
            TextColor = Colors.White,
            FontFamily = "InterSemiBold",
            FontSize = 17,
            HorizontalTextAlignment = TextAlignment.Center,
            Margin = new Thickness(16, 24),
            VerticalOptions = LayoutOptions.Start,
        };

        var torch = new Button
        {
            Text = "Light",
            Style = (Style)Microsoft.Maui.Controls.Application.Current!.Resources["SecondaryButton"],
        };
        torch.Clicked += (_, _) => _reader.IsTorchOn = !_reader.IsTorchOn;
        var cancel = new Button { Text = "Cancel" };
        SemanticProperties.SetDescription(torch, "Turn the light on or off");
        SemanticProperties.SetDescription(cancel, "Close the camera without scanning");
        cancel.Clicked += (_, _) => Close(null);
        var buttons = new Grid
        {
            ColumnSpacing = 12,
            Padding = new Thickness(16, 16, 16, 28),
            VerticalOptions = LayoutOptions.End,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
        };
        buttons.Add(torch, 0);
        buttons.Add(cancel, 1);

        Content = new Grid { Children = { _reader, frame, hint, buttons } };
    }

    public Task<string?> Result => _result.Task;

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (Window is { } window)
        {
            window.Stopped += OnWindowStopped;
        }
    }

    /// <summary>The app went to the background: close the camera instead of keeping it on.</summary>
    private void OnWindowStopped(object? sender, EventArgs e) => Close(null);

    protected override bool OnBackButtonPressed()
    {
        Close(null);
        return true;
    }

    protected override void OnDisappearing()
    {
        if (Window is { } window)
        {
            window.Stopped -= OnWindowStopped;
        }

        _reader.IsDetecting = false;
        _reader.BarcodesDetected -= OnDetected;
        _result.TrySetResult(null);
        base.OnDisappearing();
    }

    private void OnDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        var code = e.Results?.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Value))?.Value?.Trim();
        if (code is not null)
        {
            Close(code);
        }
    }

    private void Close(string? code)
    {
        if (Interlocked.Exchange(ref _closing, 1) == 1)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            _reader.IsDetecting = false;
            _result.TrySetResult(code);
            await Navigation.PopModalAsync(animated: false);
        });
    }
}
