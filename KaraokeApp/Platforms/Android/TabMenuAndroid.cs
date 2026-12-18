using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;

namespace KaraokeApp;

/// <summary>Android: меню долгого нажатия на вкладку — тёмная скруглённая панель над вкладкой с затемнением (как на iPhone). Палец можно вести по пунктам: отпустил на пункте = выбор; тап по пункту/вне панели тоже работает.</summary>
sealed class TabMenuAndroid
{
    readonly FrameLayout root;
    readonly LinearLayout panel;
    readonly List<(string Title, Action Run)> items;
    readonly List<TextView> rows = new();
    readonly ViewGroup host;
    int hot = -1;
    bool closed;

    public static TabMenuAndroid Show(Android.App.Activity act, Android.Views.View anchor, List<(string Title, Action Run)> items)
    {
        var m = new TabMenuAndroid(act, anchor, items);
        return m;
    }

    TabMenuAndroid(Android.App.Activity act, Android.Views.View anchor, List<(string Title, Action Run)> items)
    {
        this.items = items;
        float d = act.Resources.DisplayMetrics.Density;
        host = act.FindViewById<ViewGroup>(Android.Resource.Id.Content);
        if (host == null) { closed = true; return; }
        root = new FrameLayout(act);
        root.SetBackgroundColor(Android.Graphics.Color.Argb(110, 0, 0, 0));
        root.Click += (_, _) => Close(null);

        panel = new LinearLayout(act) { Orientation = Orientation.Vertical };
        var bg = new GradientDrawable();
        bg.SetColor(Android.Graphics.Color.Argb(245, 24, 18, 40));
        bg.SetCornerRadius(22 * d);
        bg.SetStroke((int)Math.Max(1, d), Android.Graphics.Color.Argb(48, 255, 255, 255));
        panel.Background = bg;
        panel.SetPadding((int)(6 * d), (int)(6 * d), (int)(6 * d), (int)(6 * d));
        panel.Elevation = 12 * d;
        for (int i = 0; i < items.Count; i++)
        {
            int idx = i;
            var tv = new TextView(act) { Text = Cut(items[i].Title), TextSize = 16, Gravity = GravityFlags.CenterVertical };
            tv.SetTextColor(items[i].Run == null ? Android.Graphics.Color.Argb(140, 255, 255, 255) : Android.Graphics.Color.White);
            tv.SetSingleLine(true);
            tv.Ellipsize = TextUtils.TruncateAt.End;
            tv.SetPadding((int)(16 * d), 0, (int)(16 * d), 0);
            tv.Click += (_, _) => Close(idx);
            panel.AddView(tv, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(48 * d)));
            rows.Add(tv);
        }
        int[] loc = new int[2]; anchor?.GetLocationInWindow(loc);
        int[] hl = new int[2]; host.GetLocationInWindow(hl);
        int w = (int)(240 * d);
        int h = (int)((items.Count * 48 + 12) * d);
        int ax = anchor != null ? loc[0] + anchor.Width / 2 : host.Width / 2;
        int x = Math.Clamp(ax - w / 2, (int)(12 * d), Math.Max((int)(12 * d), host.Width - w - (int)(12 * d)));
        int top = anchor != null ? loc[1] - hl[1] : host.Height - (int)(90 * d);
        int y = Math.Max((int)(24 * d), top - h - (int)(10 * d));
        var lp = new FrameLayout.LayoutParams(w, ViewGroup.LayoutParams.WrapContent) { LeftMargin = x, TopMargin = y };
        root.AddView(panel, lp);
        panel.Alpha = 0; panel.ScaleX = 0.85f; panel.ScaleY = 0.85f;
        panel.PivotX = w / 2f; panel.PivotY = h;
        host.AddView(root, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        panel.Animate().Alpha(1).ScaleX(1).ScaleY(1).SetDuration(340).SetInterpolator(new global::Android.Views.Animations.DecelerateInterpolator(2f)).Start();
    }

    static string Cut(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length > 50 ? s.Substring(0, 49) + "…" : s);

    int RowAt(float rawX, float rawY)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            int[] l = new int[2]; rows[i].GetLocationOnScreen(l);
            if (rawX >= l[0] && rawX <= l[0] + rows[i].Width && rawY >= l[1] && rawY <= l[1] + rows[i].Height) return i;
        }
        return -1;
    }

    /// <summary>Палец ведут по пунктам (экранные координаты).</summary>
    public void Move(float rawX, float rawY)
    {
        if (closed) return;
        int r = RowAt(rawX, rawY);
        if (r == hot) return;
        hot = r;
        for (int i = 0; i < rows.Count; i++) rows[i].SetBackgroundColor(i == r && items[i].Run != null ? Android.Graphics.Color.Argb(60, 255, 62, 165) : Android.Graphics.Color.Transparent);
        if (r >= 0) panel.PerformHapticFeedback(FeedbackConstants.ClockTick);
    }

    /// <summary>Палец отпустили: на пункте — выбор, мимо — меню остаётся.</summary>
    public void Release() { if (hot >= 0) Close(hot); }

    void Close(int? idx)
    {
        if (closed) return;
        closed = true;
        if (host == null) return;
        try { host.RemoveView(root); } catch { }
        if (idx.HasValue && idx.Value >= 0 && idx.Value < items.Count) { try { items[idx.Value].Run?.Invoke(); } catch { } }
    }
}
