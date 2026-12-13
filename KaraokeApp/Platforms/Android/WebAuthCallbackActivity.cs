using Android.App;
using Android.Content;
using Android.Content.PM;

namespace KaraokeApp;

/// <summary>Принимает возврат из браузера после входа через Google (ссылка com.karaoke.app:/oauth2redirect).</summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter(new[] { Intent.ActionView },
    Categories = new[] { Intent.CategoryDefault, Intent.CategoryBrowsable },
    DataScheme = "com.karaoke.app")]
public class WebAuthCallbackActivity : Microsoft.Maui.Authentication.WebAuthenticatorCallbackActivity
{
}
