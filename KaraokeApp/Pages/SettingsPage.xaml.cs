using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class SettingsPage : ContentPage
{
    bool downloading;

    static WeakReference<SettingsPage> live;
    static bool pendingBar;

    public SettingsPage()
    {
        InitializeComponent();
        live = new WeakReference<SettingsPage>(this);
    }

    /// <summary>«Изменить нижний бар» из меню долгого нажатия: открыть Настройки и подсветить карточку «Нижняя панель» (пару раз мигает).</summary>
    public static async void OpenBarCard()
    {
        try
        {
            pendingBar = true;
            await Shell.Current.GoToAsync("settings");
            // если страница уже была открыта, OnAppearing мог не сработать — подсветим сами
            await Task.Delay(500);
            if (pendingBar && live != null && live.TryGetTarget(out var pg)) { pendingBar = false; await pg.FlashBarAsync(); }
        }
        catch { }
    }

    async Task FlashBarAsync()
    {
        try
        {
            await Task.Delay(250);
            await Scroller.ScrollToAsync(BarCard, ScrollToPosition.Center, true);
            var old = BarCard.Stroke;
            var accent = (Color)Application.Current.Resources["AccentColor"];
            for (int i = 0; i < 3; i++)
            {
                BarCard.Stroke = new SolidColorBrush(accent);
                BarCard.StrokeThickness = 3;
                BarCard.BackgroundColor = accent.WithAlpha(0.28f);
                await BarCard.ScaleToAsync(1.03, 140, Easing.CubicOut);
                BarCard.Stroke = old;
                BarCard.StrokeThickness = 1;
                BarCard.BackgroundColor = (Color)Application.Current.Resources["SurfaceColor"];
                await BarCard.ScaleToAsync(1.0, 160, Easing.CubicIn);
                await Task.Delay(120);
            }
        }
        catch { }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (pendingBar) { pendingBar = false; _ = FlashBarAsync(); }
        VersionLabel.Text = "Версия " + Updater.CurrentVersion;
        ProfileName.Text = Account.IsSignedIn ? Profile.DisplayName : "Войти в KaraNova";
        ProfileSub.Text = Account.IsSignedIn ? Account.Email + " · управление аккаунтом" : "Треки не потеряются, а чарты станут общими";
        BackupStatus.Text = CloudBackup.HasStores ? "Треки копируются на ваши диски: " + CloudBackup.Stores.Count + " шт. Файлы лежат только у вас, не на нашем сервере." : "Сохраняйте треки на свой Google Диск, чтобы не потерять их при смене телефона.";
        NotifySwitch.IsToggled = Preferences.Get("notify_on", true);
        BarSwitch.IsToggled = Preferences.Get("tint_bar", false);
#if ANDROID
        BarNote.Text = "Выключено — полупрозрачная панель с размытием фона. Включено — тёмная и плотная.";
#endif
#if IOS
        if (!UIKit.UIDevice.CurrentDevice.CheckSystemVersion(26, 0))
        {
            BarSwitch.IsToggled = false;
            BarSwitch.IsEnabled = false;
            BarNote.Text = "Функция недоступна на вашей версии iOS. Обновитесь до iOS 26–27 или новее.";
        }
#endif
        ShowStorage();
        Refresh();
        ShowMig();
        Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () => { ShowMig(); return IsLoaded && Window != null; });
    }

    static string Size(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} ГБ" : b >= 1L << 20 ? $"{b / (double)(1L << 20):0} МБ" : $"{b / 1024} КБ";

    void ShowStorage()
    {
        int n = Library.Items.Count;
        var tracks = Task.Run(() => (Library.TracksBytes, Library.ModelsBytes));
        StorageText.Text = "Считаем…";
        _ = tracks.ContinueWith(t => MainThread.BeginInvokeOnMainThread(() =>
            StorageText.Text = $"Скачано треков: {n}\nЗанимают: {Size(t.Result.Item1)}\nНейросети: {Size(t.Result.Item2)}"));
    }

    async void OnRecheckAll(object sender, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            if (!GeminiBack.Enabled) { await DisplayAlert("Нужен Gemini", "Нет связи с сервером Gemini. Можно вставить свой ключ выше.", "OK"); return; }
            if (!await DisplayAlert("Перепроверить подпевки?", "Gemini заново прослушает все треки с текстом и найдёт подпевки. Ручные отметки не затрагиваются. Это займёт время, держите приложение открытым.", "Начать", "Отмена")) return;
            try
            {
                int n = GeminiBack.RecheckAll();
                await DisplayAlert("Запущено", n > 0 ? $"Треков в проверке: {n}. Прогресс виден в строке состояния Gemini." : "Подходящих треков нет.", "OK");
                ShowGemini();
            }
            catch (Exception ex) { Services.Dbg.Log("gemini", ex.Message); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnRecheckAll: " + ex.Message); }
    }

    void OnBarToggled(object sender, ToggledEventArgs e)
    {
        Preferences.Set("tint_bar", e.Value);
        KaraokeApp.Controls.MatteTabBar.ApplyTint();
#if IOS
        KaraokeApp.IosTabs.ApplyBarStyle();
#endif
    }

    void OnNotifyToggled(object sender, ToggledEventArgs e) => Preferences.Set("notify_on", e.Value);

    async void OnBack(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    async void OnResetAll(object sender, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            if (!await DisplayAlert("Сбросить всё?", "Все треки и нейросети будут удалены с телефона, их придётся скачивать заново. Копии на вашем Google Диске или Яндекс Диске останутся.", "Сбросить", "Отмена")) return;
            try
            {
                Playback.Stop();   // не держим открытые файлы удаляемых треков
                Library.ResetAll(true); // событие удаления не вызывается — копии на дисках целы
                ShowStorage();
                Refresh();
                await DisplayAlert("Готово", "Всё удалено с телефона.", "OK");
            }
            catch (Exception ex) { Services.Dbg.Log("сброс", ex.Message); await DisplayAlert("Не удалось сбросить", ex.Message, "OK"); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnResetAll: " + ex.Message); }
    }

    async void OnWhatsNew(object sender, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            var items = Changelog.For(Updater.CurrentVersion);
            if (items.Length == 0) { await DisplayAlert("Что нового", "Для этой версии список пуст.", "Ок"); return; }
            Updater.Pending = null; Updater.PendingNews = items;
            await Shell.Current.GoToAsync("update");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnWhatsNew: " + ex.Message); }
    }
    async void OnKaratel(object sender, EventArgs e) { await KaratelPage.ShowAsync(); }
    async void OnKaratelSettings(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("karatel-settings"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnDebug(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("debug"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnAccount(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("account"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnBackup(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("backup"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnPlayback(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("playback-settings"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnStickers(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("stickers"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnQuality(object sender, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("quality"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    void OnGeminiSave(object sender, EventArgs e)
    {
        Haptic.Tap();
        var k = (GeminiKeyEntry.Text ?? "").Trim();
        // ключ Gemini — только латиница, цифры, «-» и «_»; без пробелов, переносов и мусора из буфера
        if (k.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(k, @"^[A-Za-z0-9_\-]{20,100}$"))
        {
            GeminiKeyEntry.Text = "";
            GeminiStatus.Text = "Это не похоже на ключ Gemini (он начинается с AIza…, без пробелов)";
            return;
        }
        if (k.Length > 0) GeminiBack.Key = k;
        GeminiKeyEntry.Text = "";
        if (!GeminiBack.Enabled) { GeminiStatus.Text = "Вставьте ключ Gemini"; return; }
        GeminiBack.StartAuto();
        ShowMig();
    }

    void ShowGemini()
    {
        if (!GeminiBack.Enabled) { GeminiStatus.Text = "Ключ не задан"; GeminiKeyEntry.Placeholder = "Ключ Gemini (AIza…)"; return; }
        GeminiKeyEntry.Placeholder = "Ключ сохранён — вставьте новый, чтобы заменить";
        int todo = Library.Items.Count(x => x.HasLyrics && x.Mode == "neural" && GeminiBack.NeedsAnalysis(x));
        string st = GeminiBack.Status;
        GeminiStatus.Text = (string.IsNullOrEmpty(st) ? "Ключ сохранён" : st) + (todo > 0 ? $"\nОсталось треков: {todo}" : "");
    }

    void ShowMig()
    {
        ShowGemini();
        int split = Library.Items.Count(VocalSplit.NeedsUpdate);
        bool running = Migration.IsRunning;
        string text;
        if (running) text = "⏳ Обновляется… " + Migration.Status;
        else if (split > 0) text = $"Звук можно улучшить в треках: {split} (около 8 минут на каждый)";
        else text = "✓ Все треки обновлены";
        if (!string.IsNullOrEmpty(Migration.LastError)) text += "\nОшибка: " + Migration.LastError;
        MigStatus.Text = text;
        MigButton.IsVisible = !running;
        MigButton.Text = split > 0 ? $"Обновить все треки ({split})" : "Обновить все треки";
    }

    void OnMigrate(object sender, EventArgs e)
    {
        Haptic.Press();
        Migration.LastError = "";
        // «E» считается по тексту каждого трека: пересчитываем сразу у всех (в том числе у старых)
        int expl = 0;
        try { foreach (var t in Library.Items) if (ExplicitCheck.Check(string.IsNullOrWhiteSpace(t.SyncedLyrics) ? t.PlainLyrics : t.SyncedLyrics)) expl++; } catch { }
        if (Library.Items.Any(VocalSplit.NeedsUpdate))
        {
            Migration.Start(includeSplit: true);
            MigStatus.Text = "⏳ Обновляется…";
            MigButton.IsVisible = false;
        }
        else
        {
            ShowMig();
            MigStatus.Text += "\n✓ Проверил все треки";
        }
    }

    void RefreshPack()
    {
        var (have, total) = Services.KaratelVoice.PackStatus();
        PackStatus.Text = have >= total ? $"✓ Пак скачан ({have} фраз), голос: {Services.KaratelVoice.Voice}" : $"Скачано {have} из {total} фраз (голос: {Services.KaratelVoice.Voice})";
        double mb = Services.KaratelVoice.PackBytes() / 1048576.0;
        if (mb >= 0.1) PackStatus.Text += $" · занято {mb:0.#} МБ";
        PackButton.Text = have >= total ? "Обновить офлайн-пак" : "Скачать офлайн-пак Карателя";
    }

    async void OnPack(object sender, EventArgs e)
    {
        try
        {
            Haptic.Press();
            PackButton.IsEnabled = false;
            PackStatus.Text = "⏳ Скачиваю…";
            Services.BgJob.Start("pack", "Скачиваем голос Карателя", "Офлайн-пак");
            string res;
            try
            {
                res = await Services.KaratelVoice.DownloadPackAsync((d, t, bytes) =>
                {
                    try { Services.BgJob.Update(t > 0 ? d / (double)t : 0, null, $"{d} из {t} · {bytes / 1048576.0:0.#} МБ"); } catch { }
                    double mbDone = bytes / 1048576.0;
                    double est = d > 0 ? mbDone / d * t : 0;   // оценка полного размера по уже скачанным фразам
                    // колбэк приходит из параллельных потоков — UI трогаем только из UI-потока
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        try { PackStatus.Text = $"⏳ Скачиваю: {d} из {t} · {mbDone:0.#}" + (est > 0 ? $" из ~{est:0} МБ" : " МБ"); } catch { }
                    });
                });
            }
            catch (Exception ex)
            {
                Services.Dbg.Log("пак", "скачивание: " + ex.Message);
                res = "Не получилось скачать: " + ex.Message;
            }
            finally { Services.BgJob.End("pack", true); }
            PackButton.IsEnabled = true;
            RefreshPack();
            PackStatus.Text += "\n" + res;
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnPack: " + ex.Message); }
    }

    void Refresh()
    {
        RefreshPack();
        bool ready = ModelManager.AllReady;
        ModelStatus.Text = ready ? "Нейросети скачаны и готовы к работе"
            : "Нейросети ещё не скачаны — скачаются сами при первой обработке";
        DownloadButton.IsVisible = !ready && !downloading;
        PerfLabel.IsVisible = Prefs.LastPerf.Length > 0;
        PerfLabel.Text = "Последняя обработка: " + Prefs.LastPerf;
    }

    async void OnSiteTapped(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://localexx.ru", BrowserLaunchMode.External); }
        catch { }
    }

    async void OnDownload(object sender, EventArgs e)
    {
        try
        {
            if (downloading) return;
            downloading = true;
            DownloadButton.IsVisible = false;
            ModelProgress.IsVisible = true;
            ModelProgress.Progress = 0;
            bool bgOk = false;
            BgJob.Start("net", "Скачиваем нейросети", "KaraNova");
            try
            {
                await ModelManager.DownloadAsync(new Progress<double>(p =>
                {
                    ModelProgress.Progress = p;
                    ModelStatus.Text = $"Скачиваем… {(int)(p * 100)}%";
                    BgJob.Update(p, null, $"{(int)(p * 100)}%");
                }), CancellationToken.None);
                bgOk = true;
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не удалось скачать", ex.Message, "OK");
            }
            BgJob.End("net", bgOk);
            downloading = false;
            ModelProgress.IsVisible = false;
            Refresh();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDownload: " + ex.Message); }
    }
}
