using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Platform;
using System.Runtime.CompilerServices;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Контент уходит под закреплённую шапку (и над мини-плеером/нижней панелью) и ПЛАВНО СТАНОВИТСЯ ПРОЗРАЧНЫМ (без размытия, без подложки, без жёсткого среза).
/// Градиентная маска на самом UIScrollView; маска «привязана» к экрану (двигается обратно скроллу). Реализация своя.
/// </summary>
static class TopFade
{
    sealed class State { public CAGradientLayer Mask = new(); public IDisposable Obs; public double A, B; }
    static readonly ConditionalWeakTable<UIScrollView, State> states = new();

    static readonly List<Action> all = new();

    /// <summary>Пересчитать затухание везде (мини-плеер появился/исчез).</summary>
    public static void ReapplyAll()
    {
        foreach (var a in all.ToArray()) { try { a(); } catch { } }
    }

    public static void Attach(VisualElement lastHeader, params VisualElement[] scrolls)
    {
        foreach (var s in scrolls)
        {
            var el = s;
            void Go() { try { Apply(lastHeader, el); } catch (Exception ex) { Services.Dbg.Log("шапка", "прозрачность: " + ex.Message); } }
            all.Add(Go);
            el.HandlerChanged += (a, b) => Go();
            el.SizeChanged += (a, b) => Go();
            lastHeader.SizeChanged += (a, b) => Go();
            Go();
        }
    }

    static UIScrollView FindScroll(UIView v)
    {
        if (v is UIScrollView sv) return sv;
        foreach (var c in v.Subviews) { var r = FindScroll(c); if (r != null) return r; }
        return null;
    }

    static void Apply(VisualElement lastHeader, VisualElement el)
    {
        if (el.Handler?.PlatformView is not UIView pv) return;
        if (lastHeader.Handler?.PlatformView is not UIView hv || hv.Superview == null) return;
        var sv = FindScroll(pv);
        if (sv == null || sv.Superview == null) return;
        double h = sv.Bounds.Height; if (h <= 0) return;
        double hb = hv.Frame.Bottom;
        double top = sv.Superview.ConvertRectToView(sv.Frame, hv.Superview).Y;
        double a = Math.Clamp((hb - 60 - top) / h, 0, 1), b = Math.Clamp((hb + 4 - top) / h, 0, 1);

        if (!states.TryGetValue(sv, out var st))
        {
            st = new State();
            st.Mask.Colors = new[] { UIColor.Clear.CGColor, UIColor.Clear.CGColor, UIColor.Black.CGColor, UIColor.Black.CGColor, UIColor.Black.ColorWithAlpha((nfloat)0.07).CGColor, UIColor.Black.ColorWithAlpha((nfloat)0.07).CGColor };
            st.Mask.StartPoint = new CGPoint((nfloat)0.5, (nfloat)0);
            st.Mask.EndPoint = new CGPoint((nfloat)0.5, (nfloat)1);
            sv.Layer.Mask = st.Mask;
            var s2 = sv; var st2 = st;
            st.Obs = sv.AddObserver("contentOffset", NSKeyValueObservingOptions.New, _ => Sync(s2, st2));
            states.Add(sv, st);
        }
        // НИЗ: плавное затухание. Как в Telegram: начинается ВЫШЕ верха нижней панели (~43 пт над ней): без плеера −140, с плеером −145 (середина плашки).
        // Чем ниже, тем слабее; у самого низа почти не видно (альфа 0.07), но не ноль.
        double c = 1, d = 1;
        var win = sv.Window;
        if (win != null)
        {
            double winH = win.Bounds.Height;
            double svTop = sv.Superview.ConvertRectToView(sv.Frame, null).Y;
            double start = GlobalMini.Shown ? 145 : 140;
            c = Math.Clamp((winH - start - svTop) / h, 0, 1);
            d = Math.Clamp((winH - svTop) / h, 0, 1);
            if (c < b) c = b;
            if (d < c) d = c;
        }
        st.A = a; st.B = b;
        st.Mask.Locations = new[] { NSNumber.FromDouble(0), NSNumber.FromDouble(a), NSNumber.FromDouble(b), NSNumber.FromDouble(c), NSNumber.FromDouble(d), NSNumber.FromDouble(1) };
        Sync(sv, st);
    }

    static void Sync(UIScrollView sv, State st)
    {
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        st.Mask.Frame = new CGRect(sv.Bounds.X, sv.Bounds.Y, sv.Bounds.Width, sv.Bounds.Height);
        CATransaction.Commit();
    }
}
