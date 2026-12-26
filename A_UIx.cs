// 停车收费 ParkingFee —— 城市天际线1 mod（2026-12-26，为本机 1.21.2-f5 写；本文件照车祸 CarCrash 的 A_UIx.cs）
// 设置页控件辅助（照 ZombieOutbreak / StaffRequired）：原版滑块标签很窄，长文字会换行压到滑块上。
// 标签只放「（」前面的短标题 + 当前值，括号里的说明放鼠标悬停提示；标签不换行。Tabs = 设置页横向分页。
using System;
using System.Collections.Generic;
using ColossalFramework.UI;
using ICities;
using UnityEngine;

namespace ParkingFee
{
    static class UIx
    {
        static void Split(string s, out string main, out string tip)
        {
            int i = s.IndexOf('（'); if (i < 0) i = s.IndexOf('(');
            if (i > 0) { main = s.Substring(0, i).TrimEnd(); tip = s.Substring(i).Trim('（', '）', '(', ')', ' '); } else { main = s; tip = ""; }
        }
        static void Wide(UILabel l) { if (l == null) return; l.wordWrap = false; l.autoSize = true; }
        public static object Slider(UIHelperBase g, string label, float min, float max, float step, float val, OnValueChanged cb)
        {
            string main, tip; Split(label, out main, out tip);
            string fmt = step < 0.1f ? "0.00" : step < 1f ? "0.0" : "0";
            UILabel lbl = null;
            var sl = g.AddSlider(main, min, max, step, val, v => { cb(v); if (lbl != null) lbl.text = main + "　【" + v.ToString(fmt) + "】"; }) as UISlider;
            if (sl != null)
            {
                sl.tooltip = tip.Length > 0 ? tip : main;
                lbl = sl.parent != null ? sl.parent.Find<UILabel>("Label") : null;
                if (lbl != null) { Wide(lbl); lbl.text = main + "　【" + val.ToString(fmt) + "】"; lbl.tooltip = sl.tooltip; }
            }
            return sl;
        }
        public static object Check(UIHelperBase g, string label, bool val, OnCheckChanged cb)
        {
            string main, tip; Split(label, out main, out tip);
            var c = g.AddCheckbox(main, val, cb) as UICheckBox;
            if (c != null) { if (tip.Length > 0) c.tooltip = tip; Wide(c.label); }
            return c;
        }
        // 设置页横向分页（照 StaffRequired 0.5.8）：拿不到面板就返回 null，调用方退回单页
        public static UIHelperBase[] Tabs(UIHelperBase helper, params string[] names)
        {
            try
            {
                var root = (helper as UIHelper)?.self as UIComponent; if (root == null) return null;
                float w = Mathf.Max(600f, root.width - 20f);
                var strip = root.AddUIComponent<UITabstrip>(); strip.size = new Vector2(w, 34f);
                var cont = root.AddUIComponent<UITabContainer>(); cont.size = new Vector2(w, 1500f);
                strip.tabPages = cont;
                var res = new UIHelperBase[names.Length];
                for (int i = 0; i < names.Length; i++)
                {
                    var b = strip.AddTab(names[i]);
                    b.normalBgSprite = "SubBarButtonBase"; b.hoveredBgSprite = "SubBarButtonBaseHovered"; b.pressedBgSprite = "SubBarButtonBasePressed";
                    b.focusedBgSprite = "SubBarButtonBaseFocused"; b.disabledBgSprite = "SubBarButtonBaseDisabled";
                    b.textScale = 0.9f; b.autoSize = false; b.size = new Vector2(Mathf.Min(140f, w / names.Length - 4f), 32f);
                    var page = cont.components.Count > i ? cont.components[i] as UIPanel : null;
                    if (page == null) return null;
                    page.size = new Vector2(w, cont.height);
                    page.autoLayout = true; page.autoLayoutDirection = LayoutDirection.Vertical; page.autoLayoutPadding = new RectOffset(0, 0, 4, 4);
                    res[i] = new UIHelper(page);
                }
                strip.selectedIndex = 0;
                var pages = new List<UIComponent>(); for (int i = 0; i < names.Length; i++) pages.Add(cont.components[i]);
                PropertyChangedEventHandler<int> show = (c, idx) => { for (int i = 0; i < pages.Count; i++) pages[i].isVisible = i == idx; };
                strip.eventSelectedIndexChanged += show;
                show(strip, 0);
                return res;
            }
            catch (Exception e) { Debug.LogWarning("[ParkingFee] 设置页分页失败，用单页: " + e.Message); return null; }
        }
    }

    // 面板右下角拖拉改大小（UI 单位 = 屏幕像素 × fixedHeight/Screen.height），照 ZombieOutbreak
    public class Sizer
    {
        bool on; Vector3 start; Vector2 startSize; readonly UIPanel p; readonly Vector2 min;
        public Sizer(UIPanel panel, UIButton handle, Vector2 minSize)
        {
            p = panel; min = minSize;
            handle.eventMouseDown += (c, e) => { on = true; start = Input.mousePosition; startSize = p.size; };
        }
        public bool Update(out bool done)
        {
            done = false; if (!on) return false;
            if (!Input.GetMouseButton(0)) { on = false; done = true; return false; }
            var v = p.GetUIView(); float ratio = v != null ? v.fixedHeight / (float)Screen.height : 1f;
            Vector3 d = Input.mousePosition - start;
            var ns = new Vector2(Mathf.Max(min.x, startSize.x + d.x * ratio), Mathf.Max(min.y, startSize.y - d.y * ratio));
            if (ns == p.size) return false;
            p.size = ns; return true;
        }
        public static UIButton Handle(UIPanel p)
        {
            var b = p.AddUIComponent<UIButton>(); b.width = 18; b.height = 18; b.text = "◢"; b.textScale = 0.8f; b.tooltip = "拖动改变面板大小";
            b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; return b;
        }
    }
}
