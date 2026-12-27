// 模组入口与设置页（全中文；每项标签带默认值，详细说明在鼠标悬停提示里；改了立即生效并存盘）
using CitiesHarmony.API;
using ColossalFramework;
using ICities;
using UnityEngine;

namespace ParkingFee
{
    public class Mod : IUserMod
    {
        public string Name => "停车收费 ParkingFee 0.1.1";   // 版本号写字面量（selfcheck F 按字面量核对），和 PF.Version 一起改
        public string Description => "私家车停车按次收费：停车场每次必收，路边按几率收很便宜的一笔；收入进城市（经济面板「道路收费」一栏）。园林大道停车场不再当景点（游客位改 0，娱乐值保留）。贵了会有人不开车、或者去附近便宜的车位。Ctrl+Shift+P 开面板。";

        public void OnEnabled() { Settings.Load(); HarmonyHelper.DoOnHarmonyReady(Patches.Apply); }
        public void OnDisabled()
        {
            if (PF.Loaded) Singleton<SimulationManager>.instance.AddAction(() => PF.ApplyLots(false, "禁用模组"));
            if (HarmonyHelper.IsHarmonyInstalled) Patches.Remove();
        }

        // 回调一律读写当前 Settings.I（ZombieOutbreak 0.7.13 踩过：捕获局部变量后第一次点不生效）
        static Settings s => Settings.I;
        static void Sv() { Settings.Save(); }
        static void Lots(string why) { if (PF.Loaded) { bool on = s.Enabled && s.LotsNoVisitors; Singleton<SimulationManager>.instance.AddAction(() => PF.ApplyLots(on, why)); } }

        public void OnSettingsUI(UIHelperBase helper)
        {
            var T = UIx.Tabs(helper, "收费", "嫌贵的反应", "高级");
            UIHelperBase H(int i) => T != null ? T[Mathf.Min(i, T.Length - 1)] : helper;
            var g = H(0).AddGroup("停车收费（钱进城市收入：经济面板 → 收入 →「道路收费」一栏）");
            UIx.Check(g, "启用停车收费（默认开；关掉 = 不收费、不触发反应，停车场游客位也恢复原版）", s.Enabled, b => { s.Enabled = b; Sv(); Lots(b ? "打开总开关" : "关掉总开关"); });
            UIx.Slider(g, "路边每次 ₡（默认 1；只在抽中时收，见下一项）", 0f, 10f, 0.5f, s.RoadPrice, v => { s.RoadPrice = v; Sv(); });
            UIx.Slider(g, "路边收费几率 %（默认 30：每次路边停车按这个几率收一笔，其余免费）", 0f, 100f, 5f, s.RoadChance, v => { s.RoadChance = v; Sv(); });
            UIx.Slider(g, "小型停车场每次 ₡（默认 3；有车停进来就收）", 0f, 20f, 0.5f, s.SmallPrice, v => { s.SmallPrice = v; Sv(); });
            UIx.Slider(g, "大型停车场每次 ₡（默认 4）", 0f, 20f, 0.5f, s.LargePrice, v => { s.LargePrice = v; Sv(); });
            UIx.Slider(g, "多层停车场每次 ₡（默认 5）", 0f, 20f, 0.5f, s.MultiPrice, v => { s.MultiPrice = v; Sv(); });
            UIx.Slider(g, "其他停车场每次 ₡（默认 3：名字里带「停车 / Parking」的其他资产，例如工坊停车场）", 0f, 20f, 0.5f, s.OtherLotPrice, v => { s.OtherLotPrice = v; Sv(); });
            UIx.Slider(g, "其他建筑自带车位每次 ₡（默认 0 = 免费：商店、单位、学校等楼里自带的车位；自家车位永远免费）", 0f, 20f, 0.5f, s.OtherBldPrice, v => { s.OtherBldPrice = v; Sv(); });
            UIx.Check(g, "开车来的游客也收（默认开）", s.ChargeTourists, b => { s.ChargeTourists = b; Sv(); });
            UIx.Check(g, "停运的停车场不收费、也不往里停（默认开）：水淹、塌了烧毁、废弃、正在拆、着火、玩家关掉或断电断水、产能 0 —— 这种停车场不该照常营业，所以停车免费，司机找车位时也跳过它（整片都停运时原版兜底照停，不会没地方停）", s.CloseWhenBroken, b => { s.CloseWhenBroken = b; Sv(); });
            var lg = H(0).AddGroup("园林大道停车场改属性");
            UIx.Check(lg, "停车场不再当景点（默认开：小型/大型/多层停车场的游客位改 0，不再有人来「参观停车场」；娱乐值保留，周边地价照样涨；车位照常能停。关掉立即恢复原版游客位）", s.LotsNoVisitors, b => { s.LotsNoVisitors = b; Sv(); Lots(b ? "打开停车场改属性" : "关掉停车场改属性"); });
            g.AddButton("恢复默认（面板位置保留；重开设置页可看到新数值）", () =>
            {
                var o = s; Settings.I = new Settings { PanelX = o.PanelX, PanelY = o.PanelY, PanelW = o.PanelW, PanelH = o.PanelH, PanelCollapsed = o.PanelCollapsed, SettingsVersion = o.SettingsVersion };
                Sv(); Lots("恢复默认"); Debug.Log("[ParkingFee] 已恢复默认值");
            });

            var r = H(1).AddGroup("嫌贵的反应（按市民富裕档：低收入更敏感；默认价格下影响很小）");
            UIx.Check(r, "少开车（默认开：出门前按目的地一带的预期停车费，有一定几率这趟改走路 / 坐公交）", s.DriveLess, b => { s.DriveLess = b; Sv(); });
            UIx.Slider(r, "少开车敏感度 %/₡（默认 1.5：预期停车费每 ₡1，中等收入的人有这么大几率不开车；路边 ₡1×30% 时约 0.5%）", 0f, 10f, 0.1f, s.DriveLessPct, v => { s.DriveLessPct = v; Sv(); });
            UIx.Slider(r, "少开车几率上限 %（默认 30）", 0f, 100f, 5f, s.DriveLessMax, v => { s.DriveLessMax = v; Sv(); });
            UIx.Check(r, "停远一点（默认开：找车位时，比路边贵的停车场有一定几率跳过，去附近路边或免费车位；附近没有就照停）", s.ParkFarther, b => { s.ParkFarther = b; Sv(); });
            UIx.Slider(r, "停远一点敏感度 %/₡（默认 4：比替代车位每贵 ₡1，中等收入的人有这么大几率跳过）", 0f, 20f, 0.5f, s.FartherPct, v => { s.FartherPct = v; Sv(); });
            UIx.Slider(r, "停远一点几率上限 %（默认 50）", 0f, 100f, 5f, s.FartherMax, v => { s.FartherMax = v; Sv(); });
            UIx.Slider(r, "低收入倍率（默认 2：低收入的人对价格的敏感度是中等收入的几倍）", 0f, 5f, 0.1f, s.WealthLow, v => { s.WealthLow = v; Sv(); });
            UIx.Slider(r, "中等收入倍率（默认 1）", 0f, 5f, 0.1f, s.WealthMid, v => { s.WealthMid = v; Sv(); });
            UIx.Slider(r, "高收入倍率（默认 0.4）", 0f, 5f, 0.1f, s.WealthHigh, v => { s.WealthHigh = v; Sv(); });

            var fb = H(2).AddGroup("看得见的反馈");
            UIx.Check(fb, "收费飘字（默认开：停车场收费黄字 +₡n、路边白字 +₡n、嫌贵不开车橙字、去别处停青字）", s.FloatText, b => { s.FloatText = b; Sv(); });
            UIx.Slider(fb, "飘字最多同时几个（默认 20）", 5f, 60f, 5f, s.FloatMax, v => { s.FloatMax = v; Sv(); });
            UIx.Slider(fb, "飘字显示距离 米（默认 600，离镜头）", 100f, 3000f, 50f, s.FloatDistance, v => { s.FloatDistance = v; Sv(); });
            UIx.Check(fb, "面板事件播报（默认开；点一条跳过去）", s.Feed, b => { s.Feed = b; Sv(); });
            var tl = H(2).AddGroup("工具与诊断");
            UIx.Check(tl, "行为追踪日志（默认开；写到 ParkingFeeTrace 文件夹，给排查用）", s.Trace, b => { s.Trace = b; Sv(); });
            UIx.Slider(tl, "停车收费日志抽样：每几次记一条（默认 20；每局前 20 次都记）", 1f, 200f, 1f, s.SampleEvery, v => { s.SampleEvery = v; Sv(); });
            UIx.Slider(tl, "嫌贵反应日志抽样：每几次记一条（默认 5；每局前 20 次都记）", 1f, 100f, 1f, s.AvoidSampleEvery, v => { s.AvoidSampleEvery = v; Sv(); });
            UIx.Check(tl, "定期诊断写进游戏日志（默认开）", s.DiagLog, b => { s.DiagLog = b; Sv(); });
            UIx.Slider(tl, "心跳间隔 真实秒（默认 60：追踪日志和游戏日志里写一次累计数）", 10f, 600f, 10f, s.HeartbeatSec, v => { s.HeartbeatSec = v; Sv(); });
            tl.AddButton("面板位置和大小复位（拖丢了时用）", () => { s.PanelX = 80f; s.PanelY = 160f; s.PanelW = 380f; s.PanelH = 420f; s.PanelCollapsed = false; Sv(); PPanel.ResetPos(); });
            tl.AddButton("把当前统计写进日志", () => Debug.Log(PF.Summary()));
        }
    }
}
