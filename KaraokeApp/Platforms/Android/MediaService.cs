using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Media;
using Android.OS;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>
/// Фоновое воспроизведение: служба переднего плана с уведомлением (как у обычных плееров).
/// Без неё Android останавливает музыку, когда экран гаснет или приложение свёрнуто.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public class PlaybackService : Service
{
    const string Channel = "karanova_playback";
    const int NotifId = 4711;
    const string ActPrev = "kn.prev", ActToggle = "kn.toggle", ActNext = "kn.next", ActSync = "kn.sync";

    PowerManager.WakeLock wake;
    NoisyReceiver noisy;
    AudioManager audio;
    AudioFocusRequestClass focusReq;
    bool focusHeld, resumeOnGain;

    public override IBinder OnBind(Intent intent) => null;

    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId)
    {
        EnsureChannel();
        var n = MakeNotification();
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            StartForeground(NotifId, n, ForegroundService.TypeMediaPlayback);
        else
            StartForeground(NotifId, n);

        switch (intent?.Action)
        {
            case ActPrev: MainThread.BeginInvokeOnMainThread(Playback.Previous); break;
            case ActNext: MainThread.BeginInvokeOnMainThread(() => Playback.Next(auto: false)); break;
            case ActToggle: MainThread.BeginInvokeOnMainThread(Playback.Toggle); break;
        }

        if (Playback.Track == null) { Release(); StopForeground(StopForegroundFlags.Remove); StopSelf(); return StartCommandResult.NotSticky; }

        if (Playback.IsPlaying) { Hold(); RequestFocus(); } else { ReleaseWake(); }
        if (noisy == null)
        {
            noisy = new NoisyReceiver();
            RegisterReceiver(noisy, new IntentFilter(AudioManager.ActionAudioBecomingNoisy));
        }
        ((NotificationManager)GetSystemService(NotificationService)).Notify(NotifId, MakeNotification());
        return StartCommandResult.NotSticky;
    }

    sealed class NoisyReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context context, Intent intent)
        {
            // наушники выдернули — пауза, чтобы музыка не заиграла на весь динамик
            if (Playback.IsPlaying) MainThread.BeginInvokeOnMainThread(Playback.Pause);
        }
    }

    void EnsureChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;
        var nm = (NotificationManager)GetSystemService(NotificationService);
        if (nm.GetNotificationChannel(Channel) != null) return;
        var ch = new NotificationChannel(Channel, "Воспроизведение", NotificationImportance.Low) { Description = "Управление музыкой" };
        ch.SetShowBadge(false);
        nm.CreateNotificationChannel(ch);
    }

    PendingIntent Act(string action, int code)
    {
        var i = new Intent(this, typeof(PlaybackService)).SetAction(action);
        return PendingIntent.GetService(this, code, i, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
    }

    Notification MakeNotification()
    {
        var t = Playback.Track;
        bool playing = Playback.IsPlaying;
        var open = PackageManager.GetLaunchIntentForPackage(PackageName);
        var contentPi = PendingIntent.GetActivity(this, 0, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);

        var b = Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(this, Channel) : new Notification.Builder(this);
        b.SetSmallIcon(Android.Resource.Drawable.IcMediaPlay)
         .SetContentTitle(t?.Title ?? "KaraNova")
         .SetContentText(t?.Artist ?? "")
         .SetContentIntent(contentPi)
         .SetOngoing(playing)
         .SetShowWhen(false)
         .SetVisibility(NotificationVisibility.Public)
         .AddAction(new Notification.Action.Builder(Android.Resource.Drawable.IcMediaPrevious, "Назад", Act(ActPrev, 1)).Build())
         .AddAction(new Notification.Action.Builder(playing ? Android.Resource.Drawable.IcMediaPause : Android.Resource.Drawable.IcMediaPlay,
                    playing ? "Пауза" : "Играть", Act(ActToggle, 2)).Build())
         .AddAction(new Notification.Action.Builder(Android.Resource.Drawable.IcMediaNext, "Дальше", Act(ActNext, 3)).Build())
         .SetStyle(new Notification.MediaStyle().SetShowActionsInCompactView(0, 1, 2));
        return b.Build();
    }

    void Hold()
    {
        if (wake == null)
        {
            var pm = (PowerManager)GetSystemService(PowerService);
            wake = pm.NewWakeLock(WakeLockFlags.Partial, "KaraNova:playback");
        }
        if (!wake.IsHeld) wake.Acquire();
    }

    void ReleaseWake() { try { if (wake != null && wake.IsHeld) wake.Release(); } catch { } }

    // аудиофокус: звонок или другой плеер — ставим на паузу и возвращаем после
    void RequestFocus()
    {
        if (focusHeld) return;
        audio ??= (AudioManager)GetSystemService(AudioService);
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            focusReq = new AudioFocusRequestClass.Builder(AudioFocus.Gain)
                .SetAudioAttributes(new AudioAttributes.Builder().SetUsage(AudioUsageKind.Media).SetContentType(AudioContentType.Music).Build())
                .SetOnAudioFocusChangeListener(new FocusListener(this)).Build();
            focusHeld = audio.RequestAudioFocus(focusReq) == AudioFocusRequest.Granted;
        }
        else focusHeld = true;
    }

    sealed class FocusListener : Java.Lang.Object, AudioManager.IOnAudioFocusChangeListener
    {
        readonly PlaybackService s;
        public FocusListener(PlaybackService s) { this.s = s; }
        public void OnAudioFocusChange(AudioFocus focusChange)
        {
            if (focusChange == AudioFocus.Loss || focusChange == AudioFocus.LossTransient)
            {
                s.resumeOnGain = focusChange == AudioFocus.LossTransient && Playback.IsPlaying;
                if (Playback.IsPlaying) MainThread.BeginInvokeOnMainThread(Playback.Pause);
                if (focusChange == AudioFocus.Loss) s.focusHeld = false;
            }
            else if (focusChange == AudioFocus.Gain && s.resumeOnGain)
            {
                s.resumeOnGain = false;
                MainThread.BeginInvokeOnMainThread(() => { if (!Playback.IsPlaying) Playback.Toggle(); });
            }
        }
    }

    void Release()
    {
        ReleaseWake();
        try { if (focusReq != null) audio?.AbandonAudioFocusRequest(focusReq); } catch { }
        focusHeld = false;
    }

    public override void OnDestroy()
    {
        Release();
        if (noisy != null) { try { UnregisterReceiver(noisy); } catch { } noisy = null; }
        base.OnDestroy();
    }

    public override void OnTaskRemoved(Intent rootIntent)
    {
        // смахнули приложение из списка — музыка продолжает играть, пока её не остановят
        base.OnTaskRemoved(rootIntent);
    }

    // ---------- управление снаружи ----------

    /// <summary>Вызывается при любом изменении воспроизведения: запускает, обновляет или останавливает службу.</summary>
    public static void Sync()
    {
        try
        {
            var ctx = Android.App.Application.Context;
            var i = new Intent(ctx, typeof(PlaybackService)).SetAction(ActSync);
            if (Playback.Track == null)
            {
                ctx.StopService(i);
                return;
            }
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O) ctx.StartForegroundService(i); else ctx.StartService(i);
        }
        catch { }
    }
}

/// <summary>Выбор устройства вывода звука: динамик телефона, наушники, Bluetooth.</summary>
public static class OutputRoute
{
    public sealed class Device
    {
        public int Id;
        public string Name, Kind;
        public bool Phone, Active;
    }

    public static int PreferredId; // 0 — выбирает система

    public static string PhoneName
    {
        get
        {
            var man = Build.Manufacturer ?? "";
            var model = Build.Model ?? "";
            if (man.Length > 0 && !model.StartsWith(man, StringComparison.OrdinalIgnoreCase))
                man = char.ToUpper(man[0]) + man.Substring(1);
            else man = "";
            return (man + " " + model).Trim();
        }
    }

    static AudioManager Mgr => (AudioManager)Android.App.Application.Context.GetSystemService(Context.AudioService);

    public static void Apply(AudioTrack t)
    {
        try
        {
            if (PreferredId == 0) { t.SetPreferredDevice(null); return; }
            var d = Mgr.GetDevices(GetDevicesTargets.Outputs).FirstOrDefault(x => x.Id == PreferredId);
            t.SetPreferredDevice(d); // нет такого (отключили) — система выберет сама
        }
        catch { }
    }

    static string KindName(int t) => t switch
    {
        8 => "Bluetooth",
        26 or 27 or 30 => "Bluetooth LE",
        3 or 4 => "Проводные наушники",
        11 or 12 or 22 => "USB",
        23 => "Слуховой аппарат",
        9 or 10 => "HDMI",
        _ => "Устройство"
    };

    public static List<Device> List(int routedId)
    {
        var res = new List<Device>();
        try
        {
            foreach (var d in Mgr.GetDevices(GetDevicesTargets.Outputs))
            {
                int ty = (int)d.Type;
                // только внешние: встроенный динамик, телефонная связь и служебные выходы не показываем
                if (!(ty is 3 or 4 or 8 or 9 or 10 or 11 or 12 or 22 or 23 or 26 or 27 or 30)) continue;
                var name = d.ProductName?.ToString();
                if (string.IsNullOrWhiteSpace(name)) name = KindName(ty);
                res.Add(new Device { Id = d.Id, Name = name, Kind = KindName(ty), Active = d.Id == routedId });
            }
        }
        catch { }
        bool anyActive = res.Any(x => x.Active);
        res.Insert(0, new Device { Id = 0, Name = "Этот телефон", Kind = PhoneName, Phone = true, Active = !anyActive });
        return res;
    }

    public static void OpenBluetoothSettings()
    {
        try
        {
            var i = new Intent(Android.Provider.Settings.ActionBluetoothSettings).AddFlags(ActivityFlags.NewTask);
            Android.App.Application.Context.StartActivity(i);
        }
        catch { }
    }
}
