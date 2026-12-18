using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>Будильник Android: в назначенное время поднимает службу копирования, даже если приложение закрыто.</summary>
public static class BackupAlarm
{
    const int Req = 4712;

    static PendingIntent Pending(Context c)
    {
        var i = new Intent(c, typeof(BackupAlarmReceiver));
        return PendingIntent.GetBroadcast(c, Req, i, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    public static void Set(DateTime local)
    {
        var c = Android.App.Application.Context;
        var am = (AlarmManager)c.GetSystemService(Context.AlarmService);
        if (am == null) return;
        long ms = new DateTimeOffset(local).ToUnixTimeMilliseconds();
        var pi = Pending(c);
        bool exact = Build.VERSION.SdkInt < BuildVersionCodes.S || am.CanScheduleExactAlarms();
        if (exact) am.SetExactAndAllowWhileIdle(AlarmType.RtcWakeup, ms, pi);
        else am.SetAndAllowWhileIdle(AlarmType.RtcWakeup, ms, pi);
    }

    public static void Cancel()
    {
        var c = Android.App.Application.Context;
        var am = (AlarmManager)c.GetSystemService(Context.AlarmService);
        am?.Cancel(Pending(c));
    }
}

[BroadcastReceiver(Enabled = true, Exported = false)]
public class BackupAlarmReceiver : BroadcastReceiver
{
    public override void OnReceive(Context context, Intent intent)
    {
        try
        {
            var svc = new Intent(context, typeof(BackupService));
            if (Build.VERSION.SdkInt >= BuildVersionCodes.O) context.StartForegroundService(svc);
            else context.StartService(svc);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("BackupAlarm: " + ex); }
        // следующее срабатывание
        try { CloudBackup.Reschedule(); } catch { }
    }
}

/// <summary>Служба переднего плана на время копирования (показывает уведомление «Копирую треки»).</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public class BackupService : Service
{
    const string Channel = "karanova_backup";
    const int NotifId = 4713;

    public override IBinder OnBind(Intent intent) => null;

    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var nm = (NotificationManager)GetSystemService(NotificationService);
            nm.CreateNotificationChannel(new NotificationChannel(Channel, "Резервная копия", NotificationImportance.Low));
        }
        var b = Build.VERSION.SdkInt >= BuildVersionCodes.O ? new Notification.Builder(this, Channel) : new Notification.Builder(this);
        b.SetContentTitle("KaraNova").SetContentText("Копирую треки на ваш диск…").SetSmallIcon(Android.Resource.Drawable.StatSysUpload).SetOngoing(true);
        try
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q) StartForeground(NotifId, b.Build(), ForegroundService.TypeDataSync);
            else StartForeground(NotifId, b.Build());
        }
        catch { StopSelf(); return StartCommandResult.NotSticky; }   // запуск из фона запрещён системой — не падаем

        _ = Task.Run(async () =>
        {
            try { await CloudBackup.RunAsync(false); }
            catch { }
            finally
            {
                try { StopForeground(StopForegroundFlags.Remove); StopSelf(); } catch { }
            }
        });
        return StartCommandResult.NotSticky;
    }
}
