using Android.Graphics;
using Android.Views;
using View = Android.Views.View;
using Android.Content;

namespace KaraokeApp;

/// <summary>
/// «Жидкое» нажатие как у Apple для Android: стеклянный элемент при касании чуть вырастает, тянется за пальцем
/// (смещение ≈ 8·tanh(расстояние/90), вытягивается вдоль движения) и после отпускания пружинит обратно.
/// Физика своя (пружина с затуханием), чужой код не используется. Касания не перехватываются — работает через MainActivity.DispatchTouchEvent.
/// </summary>
public static class PressFx
{
    class Item
    {
        public WeakReference<View> View;
        public float Grow = 1.06f;
        public float AreaCache;
    }

    static readonly List<Item> Items = new();

    // состояние активного касания
    static Item active; static View av;
    static float cx, cy, fx, fy;                 // центр элемента и палец (в экранных px)
    // пружины: смещение x/y, растяжение sx/sy
    static readonly Spring X = new(0.14f, 0.20f), Y = new(0.14f, 0.20f), SX = new(0.16f, 0.22f), SY = new(0.16f, 0.22f);
    static bool running;
    static long lastTick;
    static Choreographer.IFrameCallback cb;

    class Spring
    {
        public float V, P, To, K, C;
        public Spring(float k, float c) { K = k; C = c; }
        public void Step(float dt) { V += ((To - P) * K - V * C) * dt; P += V * dt; }
        public bool Rest => Math.Abs(V) < 0.0008f && Math.Abs(To - P) < 0.0008f;
    }

    sealed class Frame : Java.Lang.Object, Choreographer.IFrameCallback
    {
        public void DoFrame(long frameTimeNanos) => Tick();
    }

    static float Dp(View v) => v.Context.Resources.DisplayMetrics.Density;

    /// <summary>Подключить эффект к нативному виду (кнопке, плашке). grow — насколько вырастает при нажатии.</summary>
    public static void Register(View v, float grow = 1.06f)
    {
        try
        {
            if (v == null) return;
            lock (Items)
            {
                Items.RemoveAll(i => !i.View.TryGetTarget(out var t) || t == null || ReferenceEquals(t, v));
                Items.Add(new Item { View = new WeakReference<View>(v), Grow = grow });
            }
            // чтобы выросшее стекло не обрезалось рамками родителей
            v.Post(() =>
            {
                try
                {
                    IViewParent p = v.Parent;
                    for (int i = 0; i < 8 && p is ViewGroup g; i++) { g.SetClipChildren(false); g.SetClipToPadding(false); p = g.Parent; }
                }
                catch { }
            });
        }
        catch { }
    }

    /// <summary>Вызывается из MainActivity для каждого касания. Ничего не поглощает.</summary>
    public static void Dispatch(MotionEvent ev)
    {
        try
        {
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Down: Begin(ev.RawX, ev.RawY); break;
                case MotionEventActions.Move: if (active != null) { fx = ev.RawX; fy = ev.RawY; Retarget(); } break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel: if (active != null) Release(); break;
            }
        }
        catch { }
    }

    static void Begin(float rx, float ry)
    {
        if (active != null) Release();
        Item best = null; View bestView = null; float bestArea = float.MaxValue;
        var loc = new int[2];
        lock (Items)
        {
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (!Items[i].View.TryGetTarget(out var v) || v == null || v.WindowToken == null) { Items.RemoveAt(i); continue; }
                if (!v.IsShown || v.Width <= 0 || v.Height <= 0 || v.Alpha < 0.05f) continue;
                v.GetLocationOnScreen(loc);
                // положение без учёта собственного смещения/масштаба — берём по текущему кадру, этого достаточно
                if (rx < loc[0] || rx > loc[0] + v.Width * v.ScaleX || ry < loc[1] || ry > loc[1] + v.Height * v.ScaleY) continue;
                float area = (float)v.Width * v.Height;
                if (area < bestArea) { bestArea = area; best = Items[i]; bestView = v; }
            }
        }
        if (best == null) return;
        if (av != null && !ReferenceEquals(av, bestView))
        {
            // прошлый элемент ещё возвращался — сбрасываем сразу, чтобы не остался растянутым
            av.TranslationX = 0; av.TranslationY = 0; av.ScaleX = 1; av.ScaleY = 1;
            X.P = Y.P = X.V = Y.V = 0; SX.P = SY.P = 1; SX.V = SY.V = 0;
        }
        active = best; av = bestView;
        av.GetLocationOnScreen(loc);
        cx = loc[0] + av.Width / 2f - av.TranslationX; cy = loc[1] + av.Height / 2f - av.TranslationY;
        fx = rx; fy = ry;
        Retarget();
        Kick();
    }

    static void Retarget()
    {
        if (av == null) return;
        float d = Dp(av);
        float dx = fx - cx, dy = fy - cy;
        float tx = 8f * d * (float)Math.Tanh(dx / (90f * d));
        float ty = 8f * d * (float)Math.Tanh(dy / (90f * d));
        // вытягивание вдоль движения пальца: по X длиннее, по Y ниже (и наоборот)
        float lx = (float)Math.Abs(Math.Tanh(dx / (90f * d))), ly = (float)Math.Abs(Math.Tanh(dy / (90f * d)));
        float g = active.Grow;
        X.To = tx; Y.To = ty;
        SX.To = g * (1f + 0.07f * lx - 0.035f * ly);
        SY.To = g * (1f + 0.07f * ly - 0.035f * lx);
    }

    static void Release()
    {
        X.To = 0; Y.To = 0; SX.To = 1; SY.To = 1;
        active = null;                  // view остаётся в av — доигрывает возврат
        Kick();
    }

    static void Kick()
    {
        if (running) return;
        running = true; lastTick = 0;
        cb ??= new Frame();
        Choreographer.Instance.PostFrameCallback(cb);
    }

    static void Tick()
    {
        var v = av;
        if (v == null) { running = false; return; }
        long now = Java.Lang.JavaSystem.NanoTime();
        float dt = lastTick == 0 ? 1f : Math.Min((now - lastTick) / 16_666_667f, 3f);   // 1 = кадр 60 Гц
        lastTick = now;
        X.Step(dt); Y.Step(dt); SX.Step(dt); SY.Step(dt);
        v.TranslationX = X.P; v.TranslationY = Y.P;
        v.ScaleX = SX.P; v.ScaleY = SY.P;
        if (active == null && X.Rest && Y.Rest && SX.Rest && SY.Rest)
        {
            v.TranslationX = 0; v.TranslationY = 0; v.ScaleX = 1; v.ScaleY = 1;
            X.P = Y.P = X.V = Y.V = 0; SX.P = SY.P = 1; SX.V = SY.V = 0;
            av = null; running = false; return;
        }
        Choreographer.Instance.PostFrameCallback(cb);
    }

    /// <summary>Перед началом нового касания пружины стартуют из текущего положения нового вида.</summary>
    static PressFx() { SX.P = SY.P = 1; SX.To = SY.To = 1; }
}
