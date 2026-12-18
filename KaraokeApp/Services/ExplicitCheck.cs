using System.Text.RegularExpressions;

namespace KaraokeApp.Services;

/// <summary>
/// Значок «E» (explicit): в тексте трека есть мат или явные упоминания наркотиков.
/// Сигареты, вейпы и обычная «трава» (как в детских песнях) не считаются: трава — только рядом со словами про курение.
/// Проверка локальная, по тексту песни; ничего никуда не отправляется.
/// </summary>
public static class ExplicitCheck
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // мат (по началу слова, чтобы не цеплять обычные слова: «хулиган», «ребята», «учебный», «небо»)
    static readonly Regex Swear = new(
        @"^(бля|блядь|блять|бляд\w*|блят\w*|блеа\w*)$" +
        @"|^(на|по|с|съ|до|от|вы|за|о|об|рас|раз|при|пере|под|в|не)?ху(?!же)[йеёяию]\w*" +
        @"|^\w{0,4}пизд\w*" +
        @"|^(за|вы|на|по|у|с|съ|от|раз|рас|до|об|пере|под|при|про|в|отъ|объ|не)?[её]б(ан|ат|ал|ну|ут|ет|ёт|ыр|ло|ля|ли|ись|ок|ёш|ёт|ё)\w*" +
        @"|^(я|ты|мы|они)?[её]бу(т|т\w*)?$" +
        @"|^(сука|суки|суку|суке|сукой|сучка|сучк\w*|сучар\w*|сучь\w*|сукин\w*)$" +
        @"|^пид[оа]р\w*|^пидр\w*|^педик\w*|^мудак\w*|^мудил\w*|^мудач\w*|^залуп\w*|^шлюх\w*|^гандон\w*|^дроч\w*|^манд[аоуеы]$" +
        @"|^fuck\w*|^motherfuck\w*|^shit\w*|^bitch\w*|^nigg\w*|^cunt\w*|^asshole\w*|^pussy$|^whore\w*|^slut\w*|^bullshit$",
        O);

    // наркотики (однозначные слова)
    static readonly Regex Drugs = new(
        @"^(героин\w*|кокаин\w*|кокс\w*|герыч\w*|герик\w*|мефедрон\w*|мефед\w*|амфетамин\w*|спайс\w*|наркот\w*|наркоман\w*|наркош\w*|нарик\w*|марихуан\w*|гашиш\w*|конопл\w*|экстази|лсд|мдма|метадон\w*|мэф|меф|амф|ширн\w*|закладк\w*|накур\w*|пыхн\w*|пыхт\w*|курнул\w*|курнем)$" +
        @"|^cocain\w*|^heroin\w*|^marijuana$|^weed$|^meth$|^methamph\w*|^ecstasy$|^lsd$|^xanax$|^percocet$|^fentanyl$|^crack$",
        O);

    // «трава/травка» — наркотик только рядом со словами про курение/дым
    static readonly Regex Grass = new(@"^(трав[аыуе]|травк\w*|трав\w{0,2})$", O);
    static readonly Regex SmokeCtx = new(@"^(кур(ю|ишь|ит|им|ите|ят|ить|ил|ила|или|нуть|ну)|покур\w*|раскур\w*|затяж\w*|косяк\w*|бошк\w*|шишк\w*|вдыха\w*|накур\w*|пыхт\w*|пыхн\w*|дунуть|дунем|гашиш\w*)$", O);

    static readonly Regex Stamp = new(@"\[\d+:\d+(?:[.:]\d+)?\]|<\d+:\d+(?:[.:]\d+)?>", RegexOptions.Compiled);
    static readonly Regex Word = new(@"[\p{L}]+", RegexOptions.Compiled);

    public static bool Check(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Length > 200_000) text = text.Substring(0, 200_000);
        text = Stamp.Replace(text, " ");
        foreach (var line in text.Split('\n'))
        {
            var words = new List<string>();
            foreach (Match m in Word.Matches(line)) words.Add(m.Value.ToLowerInvariant().Replace('ё', 'е').Replace('Ё', 'е'));
            bool grass = false, smoke = false;
            foreach (var w0 in words)
            {
                var w = w0;
                if (Swear.IsMatch(w) || Drugs.IsMatch(w)) return true;
                if (w.StartsWith("трав", StringComparison.Ordinal) && Grass.IsMatch(w)) grass = true;
                if (SmokeCtx.IsMatch(w)) smoke = true;
            }
            if (grass && smoke) return true;
        }
        return false;
    }
}
