using Foundation;

namespace KaraokeApp;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override void ReceiveMemoryWarning(UIKit.UIApplication application)
    {
        KaraokeApp.Services.Dbg.Log("память", "ПРЕДУПРЕЖДЕНИЕ О НЕХВАТКЕ ПАМЯТИ: " + KaraokeApp.Services.Dbg.Snapshot());
        base.ReceiveMemoryWarning(application);
    }

    public override bool FinishedLaunching(UIKit.UIApplication application, NSDictionary launchOptions)
    {
        KaraokeApp.Services.BgJob.Register();   // до конца запуска: задачи, что продолжаются в фоне (iOS 26)
        return base.FinishedLaunching(application, launchOptions);
    }
}
