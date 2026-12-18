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
        // файл должен лежать в нашем каталоге обновлений (внутренний кэш), быть APK нашего пакета и новее установленного
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(Microsoft.Maui.Storage.FileSystem.CacheDirectory, "updates")) + System.IO.Path.DirectorySeparatorChar;
        if (!System.IO.Path.GetFullPath(apkPath).StartsWith(root, StringComparison.Ordinal))
            throw new InvalidOperationException("Недопустимый путь обновления");
        var info = ctx.PackageManager.GetPackageArchiveInfo(apkPath, (global::Android.Content.PM.PackageInfoFlags)0);
        if (info == null || info.PackageName != ctx.PackageName)
            throw new InvalidOperationException("Файл обновления не относится к приложению");
        long newCode = Build.VERSION.SdkInt >= BuildVersionCodes.P ? info.LongVersionCode : info.VersionCode;
        var cur = ctx.PackageManager.GetPackageInfo(ctx.PackageName, (global::Android.Content.PM.PackageInfoFlags)0);
        long curCode = Build.VERSION.SdkInt >= BuildVersionCodes.P ? cur.LongVersionCode : cur.VersionCode;
        if (newCode <= curCode) throw new InvalidOperationException("Версия файла не новее установленной");
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, Authority, new Java.IO.File(apkPath));
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        ctx.StartActivity(intent);
    }
}
