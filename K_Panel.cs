// 游戏内面板（照车祸 CarCrash 的 CPanel）：能折叠、整块可拖动、右下角改大小，位置/大小/折叠状态持久化；有图例、统计、事件播报（点一条跳过去）。
// 飘字也在这里画（主线程）。只用 TryEnter 读模拟线程写的队列，读不到就跳过这一帧，不等锁。
using System;
using System.Collections.Generic;
using System.Threading;
using ColossalFramework;
using ColossalFramework.UI;
using UnityEngine;

namespace ParkingFee
{
    public class PPanel : UIPanel
    {
        static PPanel inst;
        UILabel label, legend, feedTitle, mini; UIDragHandle dragHandle; UIButton collapseBtn, sizer; Sizer resize; float next; RoundBubble bubble;
        readonly List<UIComponent> fixedParts = new List<UIComponent>();
        readonly List<UIButton> feed = new List<UIButton>(); readonly List<PF.Ev> feedEv = new List<PF.Ev>();
        int feedCount;
        const float CollapsedHeight = 40f, MinW = 340f, MinH = 300f;

        public static void Create() { if (inst == null) inst = (PPanel)UIView.GetAView().AddUIComponent(typeof(PPanel)); }
        public static void Destroy()
        {
            if (inst == null) return;
            foreach (var t in inst.tags) if (t != null) UnityEngine.Object.Destroy(t.gameObject);
            if (inst.bubble != null) UnityEngine.Object.Destroy(inst.bubble.gameObject);
            UnityEngine.Object.Destroy(inst.gameObject); inst = null;
        }
        public static void Toggle() { if (inst == null) return; if (Settings.I.PanelCollapsed && inst.bubble != null) inst.bubble.isVisible = !inst.bubble.isVisible; else inst.isVisible = !inst.isVisible; }
        public static void ResetPos() { if (inst != null) { inst.relativePosition = new Vector3(80, 160); inst.size = new Vector2(380, 420); if (inst.bubble != null) inst.bubble.ResetPos(); inst.Layout(); inst.ApplyCollapse(); } }

        public override void Start()
        {
            base.Start();
            backgroundSprite = "MenuPanel2"; isVisible = true;
            size = new Vector2(Mathf.Max(MinW, Settings.I.PanelW), Mathf.Max(MinH, Settings.I.PanelH));
            relativePosition = new Vector3(Settings.I.PanelX, Settings.I.PanelY);
            dragHandle = AddUIComponent<UIDragHandle>(); dragHandle.relativePosition = Vector3.zero; dragHandle.target = this;
            dragHandle.eventMouseUp += (c, p) => { ClampOnScreen(); Settings.I.PanelX = relativePosition.x; Settings.I.PanelY = relativePosition.y; Settings.Save(); };
            var title = AddUIComponent<UILabel>(); title.isInteractive = false; title.text = "停车收费 " + PF.Version; title.textScale = 1.1f; title.relativePosition = new Vector3(12, 10);
            fixedParts.Add(dragHandle); fixedParts.Add(title);
            collapseBtn = AddUIComponent<UIButton>(); collapseBtn.width = 28; collapseBtn.height = 26; collapseBtn.tooltip = "折叠 / 展开面板";
            collapseBtn.normalBgSprite = "ButtonMenu"; collapseBtn.hoveredBgSprite = "ButtonMenuHovered"; collapseBtn.pressedBgSprite = "ButtonMenuPressed";
            collapseBtn.eventClick += (c, p) => { Settings.I.PanelCollapsed = !Settings.I.PanelCollapsed; Settings.Save(); ApplyCollapse(); };
            fixedParts.Add(collapseBtn);
            mini = AddUIComponent<UILabel>(); mini.isInteractive = false; mini.textScale = 0.75f; mini.relativePosition = new Vector3(150, 14); fixedParts.Add(mini);
            label = AddUIComponent<UILabel>(); label.isInteractive = false; label.textScale = 0.72f; label.autoSize = false; label.wordWrap = true; label.height = 150; label.relativePosition = new Vector3(12, 40);
            legend = AddUIComponent<UILabel>(); legend.isInteractive = false; legend.textScale = 0.66f; legend.autoSize = false; legend.wordWrap = true; legend.height = 76;
            legend.text = "图例（按住面板空白处可拖动）：黄字 +₡n = 停车场收费，白字 +₡n = 路边收费（按几率，没抽到不出字）\n橙字「嫌停车贵，不开车」= 这位市民这趟改走路/坐公交；青字「嫌贵，去别处停」= 司机跳过这个停车场\n收入在经济面板「收入」里的「道路收费」一栏（和收费站同一栏）。Ctrl+Shift+P 显示/隐藏面板";
            feedTitle = AddUIComponent<UILabel>(); feedTitle.isInteractive = false; feedTitle.textScale = 0.8f; feedTitle.text = "事件播报（抽样显示，点一条跳过去）";
            for (int i = 0; i < 12; i++) feed.Add(MakeRow(i));
            sizer = Sizer.Handle(this); resize = new Sizer(this, sizer, new Vector2(MinW, MinH)); fixedParts.Add(sizer);
            bubble = RoundBubble.Create("ParkingFee", "停", "停车收费 " + PF.Version, () => { Settings.I.PanelCollapsed = false; Settings.Save(); ApplyCollapse(); });
            Layout(); ApplyCollapse();
        }

        UIButton MakeRow(int i)
        {
            var b = AddUIComponent<UIButton>(); b.height = 24; b.textScale = 0.68f; b.textHorizontalAlignment = UIHorizontalAlignment.Left; b.textPadding = new RectOffset(6, 4, 5, 0);
            b.normalBgSprite = "ButtonMenu"; b.hoveredBgSprite = "ButtonMenuHovered"; b.isVisible = false;
            int idx = i; b.eventClick += (c, p) => JumpEv(idx); feedEv.Add(default(PF.Ev));
            return b;
        }

        void Layout()
        {
            dragHandle.width = width; dragHandle.height = height;
            collapseBtn.relativePosition = new Vector3(width - 36, 6);
            label.width = width - 24;
            legend.width = width - 24; legend.relativePosition = new Vector3(12, 194);
            float y = 274; feedTitle.relativePosition = new Vector3(12, y); y += 20;
            feedCount = Mathf.Clamp((int)((height - y - 22) / 25), 0, feed.Count);
            for (int i = 0; i < feed.Count; i++) { feed[i].width = width - 24; feed[i].relativePosition = new Vector3(12, y + i * 25); }
            sizer.relativePosition = new Vector3(width - 20, height - 20);
            next = 0;
        }

        void ClampOnScreen()
        {
            var v = GetUIView(); if (v == null) return; var res = v.GetScreenResolution();
            relativePosition = new Vector3(Mathf.Clamp(relativePosition.x, 0, Mathf.Max(0, res.x - 60)), Mathf.Clamp(relativePosition.y, 0, Mathf.Max(0, res.y - 40)));
        }

        void ApplyCollapse()
        {
            bool col = Settings.I.PanelCollapsed;
            foreach (var c in components) if (!fixedParts.Contains(c)) c.isVisible = !col;
            height = col ? CollapsedHeight : Mathf.Max(MinH, Settings.I.PanelH);
            mini.isVisible = col; sizer.isVisible = !col;
            collapseBtn.text = col ? "＋" : "－";
            Layout(); ClampOnScreen();
            if (!col) foreach (var b in feed) b.isVisible = false;
            if (bubble != null) bubble.Apply(this, col);   // 折叠 = 只剩小圆圈
        }

        // 播报里存的是坐标（停车点、出发点、被跳过的停车场），只跳坐标、不跟随对象，所以不存在「对象编号被回收」的问题
        void JumpEv(int idx)
        {
            var cam = ToolsModifierControl.cameraController; if (cam == null || idx >= feedEv.Count) return;
            var p = feedEv[idx].Pos; if (p == Vector3.zero) return;
            cam.ClearTarget(); cam.m_targetPosition = p; cam.m_targetSize = Mathf.Min(cam.m_targetSize, 250f);
            Debug.Log($"[ParkingFee] 跳转：坐标 {p}（{feedEv[idx].Text}）");
        }

        int err;
        public override void Update()
        {
            base.Update();
            bool done;
            if (resize != null && resize.Update(out done)) Layout();
            if (resize != null) { resize.Update(out done); if (done) { Settings.I.PanelW = width; Settings.I.PanelH = height; Settings.Save(); } }
            try { UpdateFloats(); } catch (Exception e) { if (err++ < 3) Debug.LogWarning("[ParkingFee] 飘字异常: " + e.Message); }
            if (Time.realtimeSinceStartup < next) return;
            next = Time.realtimeSinceStartup + 0.5f;
            var s = Settings.I; var t = PF.Sum(1); var w = PF.Sum(7);
            int tl = t.N[1] + t.N[2] + t.N[3] + t.N[4], tlp = t.Paid[1] + t.Paid[2] + t.Paid[3] + t.Paid[4];
            int wl = w.N[1] + w.N[2] + w.N[3] + w.N[4], wlp = w.Paid[1] + w.Paid[2] + w.Paid[3] + w.Paid[4];
            int tn = 0; foreach (var n in t.N) tn += n;
            string tm = PF.TmpeEnabled ? "启用 " + PF.TmpeVersion : PF.TmpePresent ? "装了没启用" : "没装";
            label.text = $"今日停车收入 ₡{t.Cents / 100f:0.#}　近 7 天 ₡{w.Cents / 100f:0.#}　本局累计 ₡{PF.TotalCents / 100f:0.#}\n" +
                         $"今日停车 {tn} 次：路边 {t.N[0]}（收费 {t.Paid[0]}）、停车场 {tl}（收费 {tlp}）、其他建筑 {t.N[5]}、自家 {t.N[6]}\n" +
                         $"近 7 天：路边 {w.N[0]}（收费 {w.Paid[0]}）、停车场 {wl}（收费 {wlp}）\n" +
                         $"价格：路边 ₡{s.RoadPrice:0.#}（{s.RoadChance:0}% 几率）　小型 ₡{s.SmallPrice:0.#}　大型 ₡{s.LargePrice:0.#}　多层 ₡{s.MultiPrice:0.#}　其他停车场 ₡{s.OtherLotPrice:0.#}　楼里自带车位 免费、不管\n" +
                         $"嫌贵的反应：今日不开车 {t.Drive} 人次、去别处停 {t.Far} 次（本局 {PF.DriveAvoid} / {PF.FartherMoved}；附近没便宜的、照停 {PF.FartherFallback} 次）\n" +
                         $"停车场改属性：认出 {PF.Lots.Count} 种停车场，{PF.ModArr.Length} 种已把游客位改 0（娱乐值保留）\n" +
                         $"TM:PE：{tm}　高级停车 AI：{PF.TmpeParkingAI}{(s.Enabled ? "" : "　【总开关已关】")}";
            mini.text = $"今日 ₡{t.Cents / 100f:0.#}　近 7 天 ₡{w.Cents / 100f:0.#}"; if (bubble != null) bubble.SetSummary(mini.text);
            if (s.PanelCollapsed) return;
            PF.Ev[] evs = null;
            if (Monitor.TryEnter(PF.UiLock)) { try { evs = PF.Events.ToArray(); } finally { Monitor.Exit(PF.UiLock); } }
            if (evs == null) return;
            for (int i = 0; i < feed.Count; i++)
            {
                int e = evs.Length - 1 - i; bool show = s.Feed && e >= 0 && i < feedCount; feed[i].isVisible = show; if (!show) continue;
                feed[i].text = $"{evs[e].When}  {evs[e].Text}"; feed[i].textColor = evs[e].Col; feed[i].hoveredTextColor = Color.white; feed[i].tooltip = feed[i].text; feedEv[i] = evs[e];
            }
        }

        // ---- 飘字：标签池复用，3 秒内往上飘，数量和距离上限可设 ----
        readonly List<UILabel> tags = new List<UILabel>(); int used;
        readonly List<PF.Fx> live = new List<PF.Fx>();
        void UpdateFloats()
        {
            used = 0;
            float now = PF.Now;
            if (Monitor.TryEnter(PF.UiLock))
            {
                try { live.Clear(); PF.Floats.RemoveAll(f => now - f.T0 > 3f); live.AddRange(PF.Floats); }
                finally { Monitor.Exit(PF.UiLock); }
            }
            var cam = Camera.main; var view = UIView.GetAView();
            if (Settings.I.FloatText && cam != null && view != null && PF.Loaded)
            {
                float ratio = view.fixedHeight / (float)Screen.height; Vector3 camPos = cam.transform.position; float maxD = Settings.I.FloatDistance;
                for (int i = live.Count - 1; i >= 0 && used < (int)Settings.I.FloatMax; i--)
                {
                    var f = live[i]; float age = now - f.T0; if (age > 3f) continue;
                    Vector3 world = f.Pos + Vector3.up * (age * 3f);
                    if ((world - camPos).sqrMagnitude > maxD * maxD) continue;
                    Vector3 sp = cam.WorldToScreenPoint(world);
                    if (sp.z <= 0 || sp.x < 0 || sp.x > Screen.width || sp.y < 0 || sp.y > Screen.height) continue;
                    UILabel l;
                    if (used < tags.Count) l = tags[used];
                    else { l = view.AddUIComponent(typeof(UILabel)) as UILabel; l.textScale = 0.8f; l.backgroundSprite = "GenericPanel"; l.padding = new RectOffset(5, 5, 3, 2); l.autoSize = true; l.isInteractive = false; tags.Add(l); }
                    used++;
                    var col = f.Col; col.a = Mathf.Clamp01(1.2f - age / 3f);
                    l.text = f.Text; l.textColor = col; l.color = new Color32(20, 20, 20, (byte)(160 * col.a)); l.isVisible = true;
                    l.absolutePosition = new Vector3(sp.x * ratio - l.width / 2f, (Screen.height - sp.y) * ratio - l.height);
                }
            }
            for (int i = used; i < tags.Count; i++) if (tags[i].isVisible) tags[i].isVisible = false;
        }
    }
}
