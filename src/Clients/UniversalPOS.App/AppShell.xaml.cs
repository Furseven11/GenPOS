namespace UniversalPOS.App;

public partial class AppShell : Shell
{
    public const string StartupRoute = "//startup";
    public const string FirstRunRoute = "//firstrun";
    public const string HomeRoute = "//home";

    public AppShell()
    {
        InitializeComponent();
    }
}
