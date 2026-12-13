using Android.Content;
using Android.OS;
using Android.Provider;

namespace KaraokeApp.Audio;

/// <summary>Установка скачанного APK (обновление приложения) через системный установщик.</summary>
public static class ApkInstaller
{
    const string Authority = "com.karaoke.app.fileprovider";

    public static bool CanInstall =>
        Build.VERSION.SdkInt < BuildVersionCodes.O || Platform.AppContext.PackageManager.CanRequestPackageInstalls();

    /// <summary>Экран «Установка неизвестных приложений» для нашего приложения.</summary>
    public static void OpenInstallSettings()
    {
        var ctx = Platform.AppContext;
        var intent = new Intent(Settings.ActionManageUnknownAppSources, global::Android.Net.Uri.Parse("package:" + ctx.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        ctx.StartActivity(intent);
    }

    public static void Install(string apkPath)
    {
        var ctx = Platform.AppContext;
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, Authority, new Java.IO.File(apkPath));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        ctx.StartActivity(intent);
    }
}
