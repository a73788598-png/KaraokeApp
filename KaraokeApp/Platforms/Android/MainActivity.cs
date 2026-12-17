using Android.App;
using Android.Content.PM;

namespace KaraokeApp;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    public override bool DispatchTouchEvent(Android.Views.MotionEvent e)
    {
        try { GlobalKaratel.Spy(e); } catch { }
        return base.DispatchTouchEvent(e);
    }

    protected override void OnCreate(Android.OS.Bundle savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try
        {
            // уведомление плеера (Android 13+) и имена Bluetooth-наушников (Android 12+)
            var need = new List<string>();
            if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.Tiramisu
                && CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Permission.Granted) need.Add("android.permission.POST_NOTIFICATIONS");
            if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.S
                && CheckSelfPermission("android.permission.BLUETOOTH_CONNECT") != Permission.Granted) need.Add("android.permission.BLUETOOTH_CONNECT");
            if (need.Count > 0) RequestPermissions(need.ToArray(), 77);
        }
        catch { }
    }
}
