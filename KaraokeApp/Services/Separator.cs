using KaraokeApp.Audio;
using KaraokeApp.Models;

namespace KaraokeApp.Services;

/// <summary>
/// Полный цикл обработки трека:
/// 0 — загрузка/декодирование, 1 — основной вокал, 2 — бэк-вокал, 3 — минус, 4 — текст.
/// </summary>
public static class Separator
{
    static string Fmt(System.Diagnostics.Stopwatch w) => $"{(int)w.Elapsed.TotalMinutes}:{w.Elapsed.Seconds:00}";

    public static async Task<TrackItem> RunAsync(ProcessingJob job, string mode,
        Action<int, double> report, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N").Substring(0, 12);
        var dir = Library.TrackDir(id);
        Directory.CreateDirectory(dir);

        try
        {
            // 0. Модель (если нужна) и декодирование
            if (mode == "neural" && !ModelManager.AllReady)
            {
                await ModelManager.DownloadAsync(new Progress<double>(p => report(0, p * 0.5)), ct);
            }

            var (left, right) = await Task.Run(() =>
                AudioDecoder.DecodeTo44k(job.AudioPath, p => report(0, mode == "neural" ? 0.5 + p * 0.5 : p), ct), ct);
            int n = left.Length;
            if (n < Pcm.SampleRate) throw new Exception("Файл слишком короткий или не читается.");
            double duration = n / (double)Pcm.SampleRate;
            report(0, 1);

            if (mode == "neural")
            {
                // 1. Две нейросети: одна выделяет вокал, другая — чистую музыку; результаты усредняем
                bool light = Prefs.LightNeural;
                var perf = System.Diagnostics.Stopwatch.StartNew();
                string kimT = "", instT = "", karT = "";
                var (vL, vR) = await Task.Run(() =>
                    MdxSeparator.ExtractVocals(ModelManager.ModelPath, left, right, p => report(1, light ? p : p * 0.5), ct), ct);
                kimT = Fmt(perf);
                perf.Restart();
                float[] mL, mR;
                if (Prefs.LightNeural)
                {
                    // «Обычное»: одна нейросеть для голоса, музыка = микс − голос
                    var lmL = new float[n]; var lmR = new float[n];
                    for (int i = 0; i < n; i++) { lmL[i] = left[i] - vL[i]; lmR[i] = right[i] - vR[i]; }
                    mL = lmL; mR = lmR;
                }
                else
                {
                    var (iL, iR) = await Task.Run(() =>
                        MdxSeparator.Run(ModelManager.PathOf(ModelManager.Kind.Inst), left, right, p => report(1, 0.5 + p * 0.5), ct, out _), ct);
                    instT = Fmt(perf);
                    perf.Restart();
                    mL = iL; mR = iR;
                    for (int i = 0; i < n; i++)
                    {
                        // музыка = среднее двух оценок; голос целиком = микс − музыка
                        mL[i] = 0.5f * ((left[i] - vL[i]) + mL[i]);
                        mR[i] = 0.5f * ((right[i] - vR[i]) + mR[i]);
                        vL[i] = left[i] - mL[i];
                        vR[i] = right[i] - mR[i];
                    }
                }

                // 2. Караоке-нейросеть: основной голос отдельно от подпевок — по звучанию
                var (leadL, leadR) = await Task.Run(() =>
                    VocalSplit.LeadByKaraokeModel(left, right, p => report(2, p), ct), ct);

                karT = Fmt(perf);
                Prefs.LastPerf = $"Голос {kimT}, музыка {(light ? "—" : instT)}, подпевки {karT}";

                // 3. Пишем три дорожки
                await Task.Run(() =>
                {
                    Pcm.Write(Library.LeadPath(id), n, i => (leadL[i], leadR[i]));
                    report(3, 0.33);
                    Pcm.Write(Library.BackPath(id), n, i => (vL[i] - leadL[i], vR[i] - leadR[i]));
                    report(3, 0.66);
                    Pcm.Write(Library.MusicPath(id), n, i => (mL[i], mR[i]));
                    report(3, 1);
                }, ct);
            }
            else
            {
                // Быстрый режим: убираем центр панорамы в диапазоне голоса (бас и бочка остаются в музыке)
                var center = await Task.Run(() =>
                    CenterSplit.Extract(left, right, 120, 11000, 6, p => report(1, p), ct), ct);
                report(2, 1);
                await Task.Run(() =>
                {
                    Pcm.Write(Library.LeadPath(id), n, i => (center[i], center[i]));
                    report(3, 0.33);
                    Pcm.Write(Library.BackPath(id), n, i => (0f, 0f));
                    report(3, 0.66);
                    Pcm.Write(Library.MusicPath(id), n, i => (left[i] - center[i], right[i] - center[i]));
                    report(3, 1);
                }, ct);
            }

            // Большие массивы звука больше не нужны — освобождаем память до следующего трека (иначе после 2–3 треков iPhone вылетает)
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
            }
            catch { }

            // 4. Текст песни
            string synced = job.SyncedLyrics, plain = job.PlainLyrics;
            string title = job.Title, artist = job.Artist;
            string lyricsSource = string.IsNullOrWhiteSpace(synced) ? null : "lrclib";

            // свой файл: проверяем, не перепутаны ли название и исполнитель
            if (!string.IsNullOrWhiteSpace(job.LyricsQuery) && !string.IsNullOrWhiteSpace(artist))
            {
                var canon = await TrackInfo.CanonicalAsync(artist, title, ct);
                if (canon.HasValue) { title = canon.Value.title; artist = canon.Value.artist; }
            }
            var lyricsQuery = string.IsNullOrWhiteSpace(job.LyricsQuery) ? null : $"{artist} {title}".Trim();
            if (string.IsNullOrWhiteSpace(synced) && lyricsQuery != null)
            {
                try
                {
                    var found = await LrcLib.SearchAsync(lyricsQuery, ct);
                    var best = found.FirstOrDefault(r => r.HasSynced && Math.Abs(r.Duration - duration) < 6)
                               ?? found.FirstOrDefault(r => r.HasSynced);
                    if (best != null)
                    {
                        synced = best.SyncedLyrics;
                        plain = best.PlainLyrics;
                        lyricsSource = "lrclib";
                        title = best.Title;
                        artist = best.Artist;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* без интернета просто остаёмся без текста */ }
            }
            // Есть только текст без таймингов — подстраиваем его под голос сами
            if (string.IsNullOrWhiteSpace(synced) && !string.IsNullOrWhiteSpace(plain))
            {
                try
                {
                    var plainLines = plain.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                    synced = Lrc.Build(LyricsAligner.Align(id, plainLines, null, ct));
                    lyricsSource = "auto";
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }

            // Обложка
            try
            {
                var cover = job.CoverBytes ?? await CoverArt.FindAsync(title, artist, ct);
                if (cover != null) await File.WriteAllBytesAsync(Library.CoverPath(id, "cover.jpg"), cover, ct);
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            report(4, 1);

            try { File.Delete(job.AudioPath); } catch { }

            var item = new TrackItem
            {
                Id = id,
                Title = string.IsNullOrWhiteSpace(title) ? "Без названия" : title,
                Artist = string.IsNullOrWhiteSpace(artist) ? "Неизвестный исполнитель" : artist,
                Duration = duration,
                SyncedLyrics = synced,
                OriginalLyrics = synced,
                LyricsSource = lyricsSource,
                PlainLyrics = plain,
                Mode = mode,
                SplitVersion = VocalSplit.Version,
                NeedsFull = mode == "neural" && Prefs.LightNeural,
                Created = DateTime.Now
            };
            Library.Add(item);
            Stats.Track("karaoke", item.Title, item.Artist);
            return item;
        }
        catch
        {
            try { Directory.Delete(dir, true); } catch { }
            throw;
        }
    }
}
