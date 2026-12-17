using Foundation;

namespace KaraokeApp;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool FinishedLaunching(UIKit.UIApplication application, NSDictionary launchOptions)
    {
        NSNotificationCenter.DefaultCenter.AddObserver(UIKit.UIApplication.DidReceiveMemoryWarningNotification, _ =>
            KaraokeApp.Services.Dbg.Log("память", "ПРЕДУПРЕЖДЕНИЕ О НЕХВАТКЕ ПАМЯТИ: " + KaraokeApp.Services.Dbg.Snapshot()));
        KaraokeApp.Services.BgJob.Register();   // до конца запуска: задачи, что продолжаются в фоне (iOS 26)
        return base.FinishedLaunching(application, launchOptions);
    }
}
