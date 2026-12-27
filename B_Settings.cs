// 设置（XML 持久化到 %LOCALAPPDATA%\Colossal Order\Cities_Skylines\ParkingFee.xml）与行为追踪日志（JSONL）
// 价格单位一律是游戏里看到的 ₡；记账时 ×100 换成 EconomyManager 的「分」（原版公交票价 m_ticketPrice=100 就是 ₡1，_ALL.cs 98698）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml.Serialization;
using ColossalFramework;
using ColossalFramework.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ParkingFee
{
    public class Settings
    {
        // —— 收费 ——（用户 2026-12-26：「有人在那停车你就收费，路边的按一个概率收一个很低的费」）
        public bool Enabled = true;
        public float RoadPrice = 1f, RoadChance = 30f;                 // 路边：每次 ₡1，30% 的几率收
        public float SmallPrice = 3f, LargePrice = 4f, MultiPrice = 5f; // 园林大道小型/大型/多层停车场：每次必收
        public float OtherLotPrice = 3f;                                // 名字里带「停车/Parking」的其他停车场资产
        public float OtherBldPrice = 0f;                                // 商店、单位等自带车位的建筑（默认免费）
        public bool ChargeTourists = true;                              // 开车来的游客也收
        // —— 0.1.1 停运的停车场 ——（用户 2026-12-27：「洪水来袭的时候，我那停车场你就别让它正常运营了，就毁了。怎么还有自助买票，还嫌贵呢？」）
        public bool CloseWhenBroken = true;                             // 水淹/损毁/废弃/断电断水/产能 0 的停车场：不收费，而且找车位时跳过
        // —— 停车场改属性 ——（用户：「停车场游客设置为 0 就可以了，但娱乐值可以留着」）
        public bool LotsNoVisitors = true;
        // —— 贵了以后的反应（按市民富裕档区分，低收入更敏感）——
        public bool DriveLess = true;
        public float DriveLessPct = 1.5f, DriveLessMax = 30f;           // 每 ₡1 预期停车费让中等收入的人多大几率不开车；上限
        public bool ParkFarther = true;
        public float FartherPct = 4f, FartherMax = 50f;                 // 每 ₡1 让中等收入的人多大几率跳过这个车位；上限
        public float WealthLow = 2f, WealthMid = 1f, WealthHigh = 0.4f; // 富裕档倍率
        // —— 反馈与诊断 ——
        public bool FloatText = true;
        public float FloatMax = 20f, FloatDistance = 600f;
        public bool Feed = true, Trace = true, DiagLog = true;
        public float SampleEvery = 20f, AvoidSampleEvery = 5f, HeartbeatSec = 60f;
        // —— 面板（运行时状态，不上设置页）——
        public bool PanelCollapsed = false;
        public float PanelX = 80f, PanelY = 160f, PanelW = 380f, PanelH = 420f;
        public int SettingsVersion = 0;
        public static Settings I = new Settings();
        static string FilePath => Path.Combine(DataLocation.localApplicationData, "ParkingFee.xml");
        public static void Load()
        {
            try { if (File.Exists(FilePath)) using (var r = new StreamReader(FilePath)) I = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(r); }
            catch (Exception e) { Debug.LogWarning("[ParkingFee] 读设置失败，用默认值: " + e.Message); I = new Settings(); }
            Migrate();
        }
        const int CurrentVersion = 1;
        // 以后改默认值时在这里登记「旧默认 → 新默认」：用户没动过（还等于旧默认）的才换
        static void Migrate()
        {
            var s = I; if (s.SettingsVersion >= CurrentVersion) return;
            s.SettingsVersion = CurrentVersion; Save();
        }
        public static void Save()
        {
            try { using (var w = new StreamWriter(FilePath)) new XmlSerializer(typeof(Settings)).Serialize(w, I); }
            catch (Exception e) { Debug.LogWarning("[ParkingFee] 存设置失败: " + e.Message); }
            PTrace.SettingsDiff();
        }
    }

    // 行为追踪：每行一个 JSON，写到 %LOCALAPPDATA%\Colossal Order\Cities_Skylines\ParkingFeeTrace\trace_<开局时间>.jsonl
    // 按日志心得（skill game-mod-dev references\日志心得.md）：一局一个文件；按真实时间每 2 秒刷盘（暂停也刷）；JSON 正确转义；
    // 每条带帧号 f、昼夜钟点 dt、日历 date、开局后真实秒数 rt。事项 scripts\mod_trace_db.py --mod parking 可查。
    public static class PTrace
    {
        static readonly object L = new object(); static StreamWriter w; static float nextFlush;
        static readonly Stopwatch sw = new Stopwatch();
        public static string FilePath = "";
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static Dictionary<string, string> snap;
        static readonly HashSet<string> NotSetting = new HashSet<string> { "PanelX", "PanelY", "PanelW", "PanelH", "PanelCollapsed", "SettingsVersion" };
        public static void Open()
        {
            lock (L)
            {
                try
                {
                    CloseNoLock();
                    var dir = Path.Combine(DataLocation.localApplicationData, "ParkingFeeTrace"); Directory.CreateDirectory(dir);
                    FilePath = Path.Combine(dir, "trace_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jsonl");
                    w = new StreamWriter(FilePath, false, new UTF8Encoding(false));
                    sw.Reset(); sw.Start();
                    Debug.Log("[ParkingFee] 行为追踪日志：" + FilePath);
                }
                catch (Exception e) { Debug.LogWarning("[ParkingFee] 追踪日志打不开: " + e.Message); w = null; }
            }
            snap = Snapshot();
        }
        static void CloseNoLock() { try { if (w != null) { w.Flush(); w.Close(); } } catch { } w = null; }
        public static void Close() { lock (L) CloseNoLock(); }
        public static void E(string evt, string fields = "")
        {
            if (w == null || !Settings.I.Trace) return;
            uint f; string dt, date;
            try
            {
                var sm = Singleton<SimulationManager>.instance; f = sm.m_currentFrameIndex; float h = sm.m_currentDayTimeHour;
                dt = ((int)h).ToString("00") + ":" + ((int)((h % 1f) * 60)).ToString("00");
                date = sm.m_currentGameTime.ToString("yyyy-MM-dd HH:mm", CI);
            }
            catch { f = 0; dt = ""; date = ""; }
            string line = "{\"f\":" + f + ",\"dt\":\"" + dt + "\",\"date\":\"" + date + "\",\"rt\":" + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0", CI) + ",\"e\":" + S(evt) + (fields.Length > 0 ? "," + fields : "") + "}";
            lock (L) { try { if (w != null) w.WriteLine(line); } catch { } }
        }
        // 主线程每帧调用：按真实时间每 2 秒刷一次盘（游戏暂停时帧号不动，不能按帧号刷）
        public static void Tick()
        {
            float now = Time.realtimeSinceStartup; if (now < nextFlush) return; nextFlush = now + 2f;
            lock (L) { try { if (w != null) w.Flush(); } catch { } }
        }
        public static string P(Vector3 p) => "[" + p.x.ToString("0.0", CI) + "," + p.z.ToString("0.0", CI) + "]";
        public static string N(float v) => v.ToString("0.###", CI);
        public static string B(bool v) => v ? "true" : "false";
        public static string S(string v)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in v ?? "")
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c); break;
                }
            }
            return sb.Append('"').ToString();
        }
        static Dictionary<string, string> Snapshot()
        {
            var d = new Dictionary<string, string>();
            foreach (var fi in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (NotSetting.Contains(fi.Name)) continue;
                object v = fi.GetValue(Settings.I);
                d[fi.Name] = v is float ? ((float)v).ToString("0.###", CI) : v is bool ? ((bool)v ? "true" : "false") : Convert.ToString(v, CI);
            }
            return d;
        }
        // 全部设置写成一条 settings 事件（session_start 之后马上写）
        public static void SettingsAll()
        {
            var sb = new StringBuilder(); foreach (var kv in Snapshot()) { if (sb.Length > 0) sb.Append(','); sb.Append(S(kv.Key)).Append(':').Append(kv.Value == "true" || kv.Value == "false" ? kv.Value : S(kv.Value)); }
            E("settings", "\"values\":{" + sb + "}");
        }
        // 每次存设置时比一遍，改了哪项记一条 setting_change
        public static void SettingsDiff()
        {
            try
            {
                var now = Snapshot(); if (snap == null) { snap = now; return; }
                foreach (var kv in now) { string old; if (!snap.TryGetValue(kv.Key, out old) || old != kv.Value) E("setting_change", "\"key\":" + S(kv.Key) + ",\"old\":" + S(old ?? "") + ",\"new\":" + S(kv.Value)); }
                snap = now;
            }
            catch { }
        }
    }
}
