using Android.App;
using Android.Runtime;

namespace UniversalPOS.App;

#if DEBUG
[Application(NetworkSecurityConfig = "@xml/network_security_config_debug")]
#else
[Application(Debuggable = false, NetworkSecurityConfig = "@xml/network_security_config")]
#endif
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp()
    {
        UniversalPOS.App.Services.StartupCrashLog.HookUnhandledExceptions();
        return MauiProgram.CreateMauiApp();
    }
}
