using Foundation;

namespace KaraokeApp;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool FinishedLaunching(UIKit.UIApplication application, NSDictionary launchOptions)
    {
        KaraokeApp.Services.BgJob.Register();   // до конца запуска: задачи, что продолжаются в фоне (iOS 26)
        return base.FinishedLaunching(application, launchOptions);
    }
}
