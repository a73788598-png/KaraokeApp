using AVFoundation;
using Foundation;
using KaraokeApp.Services;
using MediaPlayer;
using UIKit;

namespace KaraokeApp;

/// <summary>Экран блокировки и пульт: что играет, пауза, следующий и предыдущий трек, перемотка.</summary>
public static class PlaybackService
{
    static bool wired;

    static void Wire()
    {
        if (wired) return;
        wired = true;
        var c = MPRemoteCommandCenter.Shared;
        c.PlayCommand.Enabled = true;
        c.PauseCommand.Enabled = true;
        c.TogglePlayPauseCommand.Enabled = true;
        c.NextTrackCommand.Enabled = true;
        c.PreviousTrackCommand.Enabled = true;
        c.ChangePlaybackPositionCommand.Enabled = true;
        c.PlayCommand.AddTarget(_ => { if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed; if (!Playback.IsPlaying) Playback.Toggle(); return MPRemoteCommandHandlerStatus.Success; });
        c.PauseCommand.AddTarget(_ => { if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed; if (Playback.IsPlaying) Playback.Toggle(); return MPRemoteCommandHandlerStatus.Success; });
        c.TogglePlayPauseCommand.AddTarget(_ => { if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed; Playback.Toggle(); return MPRemoteCommandHandlerStatus.Success; });
        c.NextTrackCommand.AddTarget(_ => { if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed; Playback.Next(auto: false); return MPRemoteCommandHandlerStatus.Success; });
        c.PreviousTrackCommand.AddTarget(_ => { if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed; Playback.Previous(); return MPRemoteCommandHandlerStatus.Success; });
        c.ChangePlaybackPositionCommand.AddTarget(e =>
        {
            if (Stats.HardBanned) return MPRemoteCommandHandlerStatus.CommandFailed;
            if (e is MPChangePlaybackPositionCommandEvent pe && !double.IsNaN(pe.PositionTime) && pe.PositionTime >= 0) Playback.Player?.Seek(pe.PositionTime);
            return MPRemoteCommandHandlerStatus.Success;
        });
    }

    static string artKey;
    static MPMediaItemArtwork artCache;

    /// <summary>Обложка трека для «Сейчас играет» (Dynamic Island, экран блокировки).</summary>
    static MPMediaItemArtwork Artwork(KaraokeApp.Models.TrackItem t)
    {
        try
        {
            string path = t.CoverFile;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            if (artKey == path && artCache != null) return artCache;
            var img = UIImage.FromFile(path);
            if (img == null) return null;
            artKey = path;
            artCache = new MPMediaItemArtwork(img.Size, _ => img);
            return artCache;
        }
        catch { return null; }
    }

    public static void Sync()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                Wire();
                var t = Playback.Track;
                var p = Playback.Player;
                if (t == null || p == null) { MPNowPlayingInfoCenter.DefaultCenter.NowPlaying = null; return; }
                var info = new MPNowPlayingInfo
                {
                    Title = t.Title,
                    Artist = t.Artist,
                    ElapsedPlaybackTime = p.Position,
                    PlaybackDuration = p.Duration,
                    PlaybackRate = Playback.IsPlaying ? 1.0 : 0.0
                };
                var art = Artwork(t);
                if (art != null) info.Artwork = art;
                MPNowPlayingInfoCenter.DefaultCenter.NowPlaying = info;
            }
            catch { }
        });
    }
}

/// <summary>На iOS устройство вывода выбирает система (пункт управления).</summary>
public static class OutputRoute
{
    public sealed class Device
    {
        public int Id;
        public string Name, Kind;
        public bool Phone, Active;
    }

    public static int PreferredId;
    public static string PhoneName => UIDevice.CurrentDevice.Name;

    public static List<Device> List(int routedId)
    {
        var res = new List<Device>();
        try
        {
            foreach (var o in AVAudioSession.SharedInstance().CurrentRoute.Outputs)
                res.Add(new Device { Id = res.Count + 1, Name = o.PortName, Kind = o.PortType?.ToString() ?? "", Active = true, Phone = o.PortType == AVAudioSession.PortBuiltInSpeaker });
        }
        catch { }
        if (res.Count == 0) res.Add(new Device { Id = 0, Name = "Этот iPhone", Kind = PhoneName, Phone = true, Active = true });
        return res;
    }

    /// <summary>Системный выбор вывода звука (AirPlay / Bluetooth) — тот же, что в Пункте управления.</summary>
    public static void OpenSystemPicker()
    {
        try
        {
            UIWindow win = null;
            foreach (var sc in UIApplication.SharedApplication.ConnectedScenes)
                if (sc is UIWindowScene ws) { win = ws.Windows.FirstOrDefault(w => w.IsKeyWindow) ?? ws.Windows.FirstOrDefault(); if (win != null) break; }
            var vc = win?.RootViewController;
            while (vc?.PresentedViewController != null) vc = vc.PresentedViewController;
            if (vc?.View == null) { OpenBluetoothSettings(); return; }
            var pv = new AVKit.AVRoutePickerView(new CoreGraphics.CGRect(0, 0, 2, 2)) { Alpha = 0.02f };
            vc.View.AddSubview(pv);
            foreach (var sub in pv.Subviews)
                if (sub is UIButton b) b.SendActionForControlEvents(UIControlEvent.TouchUpInside);
            NSTimer.CreateScheduledTimer(15, _ => pv.RemoveFromSuperview());
        }
        catch { OpenBluetoothSettings(); }
    }

    public static void OpenBluetoothSettings()
    {
        try { UIApplication.SharedApplication.OpenUrl(new NSUrl(UIApplication.OpenSettingsUrlString), new UIApplicationOpenUrlOptions(), null); }
        catch { }
    }
}
