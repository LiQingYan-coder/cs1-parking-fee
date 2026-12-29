// 核心：停车场识别与改属性、按次收费记账、两种「嫌贵」反应的判定、统计、事件播报、飘字队列。
// 行号都指反编译 %TEMP%\cs_mod_dl\dec_out\_ALL.cs（本机 1.21.2-f5）；TM:PE 行号指事项 data\raw\parkingfee_20261226\tmpe_TrafficManager_ALL.cs（本机 11.9.4 反编译）。
//
// 【停车场改属性，为什么只动游客位】园林大道的小型/大型/多层停车场是 ParkBuildingAI（54530），带 m_visitPlaceCount0/1/2（54533–54539，默认 50）
//   和 m_entertainmentAccumulation（54542）。车能停是因为模型道具带 PropInfo.m_parkingSpaces，PassengerCarAI.FindParkingSpaceBuilding（443661）
//   按道具找车位，和游客位无关。把游客位改 0 之后（读 ParkBuildingAI.ProduceGoods 55058–55240）：
//   - 娱乐值：num = productionRate × m_entertainmentAccumulation（55075），在 finalProductionRate 判断（55171）之前就加给公园片区/周边（55137/55148），不受影响；
//   - 游客位：num7/8/9 = 0 → num10 = Max(1, 0) = 1（55191），不会除零；num13+14+15 = 0 → 不再发参观需求单（55237），没人再来「参观停车场」；
//   - 公园片区：m_tempVisitorCapacity 少加这栋的份（55188），片区「游客容量」变小；升级看 m_totalVisitorCount（累计，135795）和娱乐值（135979），
//     累计游客数不会倒退，只是这栋不再带来新游客；娱乐值照旧。门票收入按来访人数算，停车场本来就不该有门票。
//   - 道路连接：RequireRoadAccess 在游客位全 0 时退回父类（56449–56451），父类只看垃圾（58656）。为了不改变原版连路判定，补丁 RoadAccessPostfix
//     对被改过的停车场仍返回 true（和改之前一样）。
//   - 新放的停车场 CreateBuilding（54777）按当时的游客位建参观单元；关掉开关恢复时，本模组对这些楼补调 BuildingAI.EnsureCitizenUnits（20013，按现有单元补足，幂等），
//     和读档时 BuildingLoaded（54804–54808）一样。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using ColossalFramework;
using ColossalFramework.Globalization;
using ColossalFramework.Plugins;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace ParkingFee
{
    // 停车位置分类（日志里写英文名，面板写中文）
    public enum Loc : byte { Road = 0, Small = 1, Large = 2, Multi = 3, OtherLot = 4, OtherBld = 5, Home = 6 }

    public static class PF
    {
        public const string Version = "0.1.4";
        public static volatile bool Loaded;
        static Settings s => Settings.I;
        public static readonly string[] LocName = { "路边", "小型停车场", "大型停车场", "多层停车场", "其他停车场", "其他建筑自带车位", "自家车位" };
        public static readonly string[] LocKey = { "road", "small", "large", "multi", "other_lot", "other_bld", "home" };
        const int NL = 7;
        static readonly Stopwatch clock = Stopwatch.StartNew();
        public static float Now => (float)clock.Elapsed.TotalSeconds;
        [ThreadStatic] static System.Random rng;
        public static float Rand() { if (rng == null) rng = new System.Random(Environment.TickCount ^ Thread.CurrentThread.ManagedThreadId); return (float)rng.NextDouble(); }

        // ================= 停车场识别 =================
        // Cat 按 BuildingInfo.m_prefabDataIndex 索引：0 = 不是停车场，1 小型，2 大型，3 多层，4 其他停车场（名字带停车/Parking 但不是 ParkBuildingAI）
        public static byte[] Cat = new byte[0];
        public class LotInfo { public BuildingInfo Info; public string Name, Title, Why; public byte Cat; public int Spaces, V0, V1, V2, Ent, Cells, Count; public bool Exact, Modified; }
        public static readonly List<LotInfo> Lots = new List<LotInfo>();
        public static readonly List<string> Skipped = new List<string>();   // ParkBuildingAI 带车位、但名字不像停车场 → 不当停车场（写进日志供核对）
        public static volatile ParkBuildingAI[] ModArr = new ParkBuildingAI[0];

        static string Title(BuildingInfo info)
        {
            try { string t = info.GetLocalizedTitle(); if (string.IsNullOrEmpty(t) || t.Contains("BUILDING_TITLE")) return ""; return t; } catch { return ""; }
        }
        static int CountSpaces(BuildingInfo info)
        {
            int n = 0; if (info.m_props == null) return 0;
            foreach (var p in info.m_props)
            {
                var fp = p?.m_finalProp; if (fp == null || fp.m_parkingSpaces == null) continue;
                foreach (var ps in fp.m_parkingSpaces) if (ps.m_type == VehicleInfo.VehicleType.None || (ps.m_type & VehicleInfo.VehicleType.Car) != 0) n++;
            }
            return n;
        }
        static bool Has(string low, params string[] kw) { foreach (var k in kw) if (low.Contains(k)) return true; return false; }

        // 读档时扫一遍所有建筑 prefab。认作停车场的条件：模型带汽车车位（m_hasParkingSpaces，80720），且名字或本地化标题带 parking / 停车。
        // ParkBuildingAI 的再按关键词分小型/大型/多层（多层：garage/multi/stor/level/deck/多层/立体；大型：large/big/大型；小型：small/小型），
        // 都没有就按车位数（≥ 60 算大型）。识别结果、原游客位、娱乐值写进日志 lots 事件。
        public static void ScanPrefabs()
        {
            Lots.Clear(); Skipped.Clear();
            int n = Mathf.Max(1, PrefabCollection<BuildingInfo>.PrefabCount()); var cat = new byte[n];
            int loaded = PrefabCollection<BuildingInfo>.LoadedCount();
            for (uint i = 0; i < loaded; i++)
            {
                BuildingInfo info; try { info = PrefabCollection<BuildingInfo>.GetLoaded(i); } catch { continue; }
                if (info == null || info.m_prefabDataIndex < 0 || info.m_prefabDataIndex >= n) continue;
                if ((info.m_hasParkingSpaces & VehicleInfo.VehicleType.Car) == 0) continue;
                string name = info.name ?? "", title = Title(info), low = (name + " " + title).ToLowerInvariant();
                int spaces = CountSpaces(info);
                var park = info.m_buildingAI as ParkBuildingAI;
                bool lotName = Has(low, "parking", "停车");
                if (!lotName) { if (park != null && spaces > 0) Skipped.Add(name + "（" + title + "，车位 " + spaces + "）"); continue; }
                byte c; string why;
                if (park != null)
                {
                    if (Has(low, "garage", "multi", "stor", "level", "deck", "多层", "立体")) { c = 3; why = "关键词=多层"; }
                    else if (Has(low, "large", "big", "大型")) { c = 2; why = "关键词=大型"; }
                    else if (Has(low, "small", "小型")) { c = 1; why = "关键词=小型"; }
                    else { c = (byte)(spaces >= 60 ? 2 : 1); why = "按车位数 " + spaces; }
                }
                else { c = 4; why = "名字带停车，AI=" + (info.m_buildingAI != null ? info.m_buildingAI.GetType().Name : "?"); }
                cat[info.m_prefabDataIndex] = c;
                Lots.Add(new LotInfo
                {
                    Info = info, Name = name, Title = title, Why = why, Cat = c, Spaces = spaces, Cells = info.m_cellWidth * info.m_cellLength,
                    Exact = park != null && park.GetType() == typeof(ParkBuildingAI),
                    V0 = park != null ? park.m_visitPlaceCount0 : 0, V1 = park != null ? park.m_visitPlaceCount1 : 0, V2 = park != null ? park.m_visitPlaceCount2 : 0,
                    Ent = park != null ? park.m_entertainmentAccumulation : 0
                });
            }
            Cat = cat;
            CountLotBuildings();
        }
        public static void CountLotBuildings()
        {
            try
            {
                var bm = Singleton<BuildingManager>.instance; var buf = bm.m_buildings.m_buffer;
                var byInfo = new Dictionary<BuildingInfo, LotInfo>(); foreach (var l in Lots) { l.Count = 0; byInfo[l.Info] = l; }
                for (int i = 1; i < buf.Length; i++)
                {
                    if ((buf[i].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) continue;
                    var info = buf[i].Info; LotInfo l; if (info != null && byInfo.TryGetValue(info, out l)) l.Count++;
                }
            }
            catch { }
        }
        public static void TraceLots()
        {
            var sb = new StringBuilder();
            foreach (var l in Lots)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append("{\"prefab\":").Append(PTrace.S(l.Name)).Append(",\"title\":").Append(PTrace.S(l.Title)).Append(",\"cat\":").Append(PTrace.S(LocKey[l.Cat]))
                  .Append(",\"why\":").Append(PTrace.S(l.Why)).Append(",\"spaces\":").Append(l.Spaces).Append(",\"cells\":").Append(l.Cells)
                  .Append(",\"ai_exact_park\":").Append(PTrace.B(l.Exact)).Append(",\"visit_orig\":[").Append(l.V0).Append(',').Append(l.V1).Append(',').Append(l.V2)
                  .Append("],\"entertainment\":").Append(l.Ent).Append(",\"modified\":").Append(PTrace.B(l.Modified)).Append(",\"buildings\":").Append(l.Count).Append('}');
            }
            var sk = new StringBuilder(); foreach (var x in Skipped) { if (sk.Length > 0) sk.Append(','); sk.Append(PTrace.S(x)); }
            PTrace.E("lots", "\"count\":" + Lots.Count + ",\"lots\":[" + sb + "],\"park_ai_with_spaces_not_lot\":[" + sk + "]");
            foreach (var l in Lots) Debug.Log($"[ParkingFee] 停车场识别：{l.Name}「{l.Title}」→ {LocName[l.Cat]}（{l.Why}；车位 {l.Spaces}，原游客位 {l.V0}/{l.V1}/{l.V2}，娱乐值 {l.Ent}，城里 {l.Count} 栋）");
            if (Lots.Count == 0) Debug.Log("[ParkingFee] 没认出任何停车场 prefab（没有园林大道或没放过停车场资产）");
        }

        static MethodInfo ensureUnits;
        // 改/恢复游客位。只改 AI 恰好是 ParkBuildingAI 的小型/大型/多层（子类可能自己用这几个字段，不碰）。读档线程或模拟线程调用。
        public static void ApplyLots(bool on, string why, bool fixUnits = true)
        {
            int changed = 0, restored = 0, units = 0; var restoredInfos = new HashSet<BuildingInfo>(); var mod = new List<ParkBuildingAI>();
            foreach (var l in Lots)
            {
                if (!l.Exact || l.Cat < 1 || l.Cat > 3) continue;
                var ai = l.Info.m_buildingAI as ParkBuildingAI; if (ai == null) continue;
                if (on)
                {
                    if (!l.Modified) { l.V0 = ai.m_visitPlaceCount0; l.V1 = ai.m_visitPlaceCount1; l.V2 = ai.m_visitPlaceCount2; ai.m_visitPlaceCount0 = ai.m_visitPlaceCount1 = ai.m_visitPlaceCount2 = 0; l.Modified = true; changed++; }
                    mod.Add(ai);
                }
                else if (l.Modified) { ai.m_visitPlaceCount0 = l.V0; ai.m_visitPlaceCount1 = l.V1; ai.m_visitPlaceCount2 = l.V2; l.Modified = false; restored++; restoredInfos.Add(l.Info); }
            }
            ModArr = mod.ToArray();
            if (restoredInfos.Count > 0 && fixUnits)
            {
                try
                {
                    if (ensureUnits == null) ensureUnits = typeof(BuildingAI).GetMethod("EnsureCitizenUnits", BindingFlags.Instance | BindingFlags.NonPublic, null,
                        new[] { typeof(ushort), typeof(Building).MakeByRefType(), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int) }, null);
                    var buf = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                    for (int i = 1; i < buf.Length && ensureUnits != null; i++)
                    {
                        if ((buf[i].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) continue;
                        var info = buf[i].Info; if (info == null || !restoredInfos.Contains(info)) continue;
                        var ai = (ParkBuildingAI)info.m_buildingAI; int v = ai.m_visitPlaceCount0 + ai.m_visitPlaceCount1 + ai.m_visitPlaceCount2;
                        var args = new object[] { (ushort)i, buf[i], 0, 0, v * 3 / 2, 0, 0 };   // 照 BuildingLoaded 54807–54808
                        ensureUnits.Invoke(ai, args); buf[i] = (Building)args[1]; units++;
                    }
                }
                catch (Exception e) { Err("恢复游客位后补参观单元", e); }
            }
            PTrace.E("lots_apply", $"\"on\":{PTrace.B(on)},\"why\":{PTrace.S(why)},\"changed\":{changed},\"restored\":{restored},\"units_fixed\":{units}");
            Debug.Log($"[ParkingFee] 停车场游客位{(on ? "改 0" : "恢复")}（{why}）：改 {changed} 种，恢复 {restored} 种，补参观单元 {units} 栋");
        }
        public static bool IsModifiedLot(ParkBuildingAI ai) { var a = ModArr; for (int i = 0; i < a.Length; i++) if (ReferenceEquals(a[i], ai)) return true; return false; }

        // ================= 价格与判定 =================
        public static float Price(Loc l)
        {
            switch (l)
            {
                case Loc.Road: return s.RoadPrice;
                case Loc.Small: return s.SmallPrice;
                case Loc.Large: return s.LargePrice;
                case Loc.Multi: return s.MultiPrice;
                case Loc.OtherLot: return s.OtherLotPrice;
                case Loc.OtherBld: return 0f;   // 0.1.3：楼里自带的车位是人家自己的，永远免费、不管
                default: return 0f;
            }
        }
        // 市民心里的「预期价」：路边按几率打折
        public static float Expected(Loc l) => l == Loc.Road ? s.RoadPrice * Mathf.Clamp01(s.RoadChance / 100f) : Price(l);
        public static float WealthFactor(Citizen.Wealth w) => w == Citizen.Wealth.Low ? s.WealthLow : w == Citizen.Wealth.High ? s.WealthHigh : s.WealthMid;
        public static string WealthName(Citizen.Wealth w) => w == Citizen.Wealth.Low ? "低收入" : w == Citizen.Wealth.High ? "高收入" : "中等收入";
        public static string WealthKey(Citizen.Wealth w) => w == Citizen.Wealth.Low ? "low" : w == Citizen.Wealth.High ? "high" : "mid";
        // 几率 = min(上限, 每₡1的百分比 × 费用₡ × 富裕档倍率) / 100
        public static float Prob(float fee, Citizen.Wealth w, float pct, float max) => fee <= 0f ? 0f : Mathf.Clamp(pct * fee * WealthFactor(w), 0f, max) / 100f;

        static byte CatOf(BuildingInfo info) { if (info == null) return 0; int i = info.m_prefabDataIndex; var c = Cat; return i >= 0 && i < c.Length ? c[i] : (byte)0; }
        public static Loc BuildingLoc(ushort b, uint owner)
        {
            var buf = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            if (owner != 0 && Singleton<CitizenManager>.instance.m_citizens.m_buffer[owner].m_homeBuilding == b) return Loc.Home;
            byte c = CatOf(buf[b].Info);
            if (c == 0 && buf[b].m_parentBuilding != 0) c = CatOf(buf[buf[b].m_parentBuilding].Info);   // 子建筑（多层停车场可能拆成几块）看父建筑
            return c == 0 ? Loc.OtherBld : (Loc)c;
        }
        // 车停在哪：看停车点落在哪栋「带汽车车位」的建筑占地里（建筑网格 270×270、每格 64 米，443631；本地坐标轴照 Building.CalculatePosition 77657–77663）。
        // 不在任何这种建筑里 = 路边。原版和 TM:PE 最后都调 VehicleManager.CreateParkedVehicle（466830）落地，这个判法两边一样。
        public static Loc Classify(Vector3 pos, uint owner, out ushort bid)
        {
            bid = 0;
            var bm = Singleton<BuildingManager>.instance; var buf = bm.m_buildings.m_buffer;
            int gx = Mathf.Clamp((int)(pos.x / 64f + 135f), 0, 269), gz = Mathf.Clamp((int)(pos.z / 64f + 135f), 0, 269);
            int bestArea = int.MaxValue;
            for (int z = Mathf.Max(0, gz - 1); z <= Mathf.Min(269, gz + 1); z++)
                for (int x = Mathf.Max(0, gx - 1); x <= Mathf.Min(269, gx + 1); x++)
                {
                    ushort b = bm.m_buildingGrid[z * 270 + x]; int guard = 0;
                    while (b != 0 && guard++ < 49152)
                    {
                        if ((buf[b].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) == Building.Flags.Created)
                        {
                            var info = buf[b].Info;
                            if (info != null && (info.m_hasParkingSpaces & VehicleInfo.VehicleType.Car) != 0 && Inside(ref buf[b], pos, 1f))
                            { int area = buf[b].Width * buf[b].Length; if (area < bestArea) { bestArea = area; bid = b; } }
                        }
                        b = buf[b].m_nextGridBuilding;
                    }
                }
            return bid == 0 ? Loc.Road : BuildingLoc(bid, owner);
        }
        static bool Inside(ref Building bd, Vector3 p, float margin)
        {
            float a = bd.m_angle, dx = p.x - bd.m_position.x, dz = p.z - bd.m_position.z;
            float lx = dx * Mathf.Cos(a) + dz * Mathf.Sin(a), lz = dx * Mathf.Sin(a) - dz * Mathf.Cos(a);
            return Mathf.Abs(lx) <= bd.Width * 4f + margin && Mathf.Abs(lz) <= bd.Length * 4f + margin;
        }

        // 0.1.3（用户 12-27：「如果他去的那个地方自带停车场，那就跟我没关系了……小人也不需要说什么，比如『哎呀没地了』。你只需要对路边和我官方设的那几个停车场做操作」）
        //   目的地这栋楼（或它的父建筑）自带汽车车位、又不是官方停车场 → 当作人家给自己员工/顾客准备的车位：不劝他少开车、不让他停远、不飘字。
        public static int DestOwnSkips;
        public static bool DestHasOwnParking(ushort tgt)
        {
            if (tgt == 0) return false;
            var buf = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            ushort b = tgt; if (buf[b].m_parentBuilding != 0) b = buf[b].m_parentBuilding;
            if ((buf[b].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) return false;
            var info = buf[b].Info; if (info == null || (info.m_hasParkingSpaces & VehicleInfo.VehicleType.Car) == 0) return false;
            return CatOf(info) == 0;
        }
        static ushort DestOf(uint citizen)
        {
            if (citizen == 0) return 0;
            ushort inst = Singleton<CitizenManager>.instance.m_citizens.m_buffer[citizen].m_instance; if (inst == 0) return 0;
            return Singleton<CitizenManager>.instance.m_instances.m_buffer[inst].m_targetBuilding;
        }

        // ================= 统计 =================
        public static long TotalCents; public static readonly long[] CentsBy = new long[NL]; public static readonly int[] NBy = new int[NL], PaidBy = new int[NL];
        public static int ParkCtx, ParkCreated, SpawnOutside, OwnerMismatch, Errors;
        public static int DriveChecks, DriveAvoid, FartherSearch, FartherRejLot, FartherRejRoad, FartherMoved, FartherFallback;
        // 按日历日的环形桶（今日 / 近 7 天）
        const int R = 8;
        static readonly int[] dKey = new int[R]; static readonly long[] dCents = new long[R];
        static readonly int[,] dN = new int[R, NL], dPaid = new int[R, NL]; static readonly int[] dDrive = new int[R], dFar = new int[R];
        public static int Today() { try { return (int)(Singleton<SimulationManager>.instance.m_currentGameTime.Ticks / TimeSpan.TicksPerDay); } catch { return 0; } }
        static int Slot(int day)
        {
            int k = ((day % R) + R) % R;
            if (dKey[k] != day) { dKey[k] = day; dCents[k] = 0; dDrive[k] = 0; dFar[k] = 0; for (int l = 0; l < NL; l++) { dN[k, l] = 0; dPaid[k, l] = 0; } }
            return k;
        }
        public struct DayStat { public long Cents; public int[] N, Paid; public int Drive, Far; }
        public static DayStat Sum(int days)
        {
            var r = new DayStat { N = new int[NL], Paid = new int[NL] }; int t = Today();
            for (int k = 0; k < R; k++)
            {
                int d = dKey[k]; if (d > t || d <= t - days || (d == 0 && t != 0)) continue;
                r.Cents += dCents[k]; r.Drive += dDrive[k]; r.Far += dFar[k];
                for (int l = 0; l < NL; l++) { r.N[l] += dN[k, l]; r.Paid[l] += dPaid[k, l]; }
            }
            return r;
        }
        // 「少开车」用的区域预期价：54×54 格（每格 320 米），按各类停车位置的次数加权当前价格（改价立即反映）。每过一个游戏日衰减到 0.85
        const int G = 54; static readonly float[] grid = new float[G * G * NL]; static readonly float[] gAll = new float[NL];
        static int Cell(Vector3 p) { int x = Mathf.Clamp((int)((p.x + 8640f) / 320f), 0, G - 1), z = Mathf.Clamp((int)((p.z + 8640f) / 320f), 0, G - 1); return z * G + x; }
        public static float ExpectedFee(Vector3 p, out float samples)
        {
            int c = Cell(p) * NL; float n = 0, sum = 0;
            for (int l = 0; l < NL; l++) { n += grid[c + l]; sum += grid[c + l] * Expected((Loc)l); }
            samples = n; if (n >= 3f) return sum / n;
            n = 0; sum = 0; for (int l = 0; l < NL; l++) { n += gAll[l]; sum += gAll[l] * Expected((Loc)l); }
            samples = -n; return n >= 10f ? sum / n : 0f;   // samples < 0 表示用的是全城平均
        }
        static int lastDecayDay = int.MinValue;
        // 模拟线程每 256 帧调一次：日历日变了就衰减、写一条当天小结
        public static void SimTick()
        {
            if (!Loaded) return;
            int t = Today(); if (lastDecayDay == int.MinValue) { lastDecayDay = t; return; }
            if (t == lastDecayDay) return;
            int k = Slot(lastDecayDay); var y = new DayStat { N = new int[NL], Paid = new int[NL] }; y.Cents = dCents[k];
            var sb = new StringBuilder(); for (int l = 0; l < NL; l++) { if (sb.Length > 0) sb.Append(','); sb.Append(PTrace.S(LocKey[l])).Append(":[").Append(dN[k, l]).Append(',').Append(dPaid[k, l]).Append(']'); }
            PTrace.E("day_summary", $"\"day\":{lastDecayDay},\"income\":{PTrace.N(dCents[k] / 100f)},\"by_loc_n_paid\":{{{sb}}},\"drive_less\":{dDrive[k]},\"park_farther\":{dFar[k]}");
            lastDecayDay = t;
            for (int i = 0; i < grid.Length; i++) grid[i] *= 0.85f;
            for (int l = 0; l < NL; l++) gAll[l] *= 0.85f;
        }

        // ================= 0.1.1 停运的停车场：不收费、找车位时跳过 =================
        // 用户 2026-12-27：「洪水来袭的时候，我那停车场你就别让它正常运营了，就毁了。怎么还有自助买票，还嫌贵呢？」
        // 原版判定（反编译核过 _ALL.cs 14080/14184：水淹时置 Building.Flags.Flooded，水退了再清掉；Collapsed 和 BurnedDown 是同一位 0x400000）：
        //   水淹 / 塌了烧毁 / 废弃 / 正在拆 / 还没建好 / 玩家关掉或断电断水（PlayerBuilding 非 Active） / 产能 0 → 都算停运。
        // 停运期间：不收费（钱也不进城市），而且找车位时**跳过它**（淹了就别往里停；原版搜索全被跳过时补丁会兜底照停，不会没地方停车）。
        public static int ClosedFree, ClosedSkip;
        public static bool OutOfService(ushort b, out string why)
        {
            why = "";
            if (b == 0) return false;
            var bd = Singleton<BuildingManager>.instance.m_buildings.m_buffer[b];
            var fl = bd.m_flags;
            if ((fl & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) { why = "已拆除"; return true; }   // 0.1.2：楼已经不在了（编号会被回收）
            if ((fl & Building.Flags.Flooded) != 0) { why = "水淹"; return true; }
            if ((fl & Building.Flags.Collapsed) != 0) { why = "损毁"; return true; }
            if ((fl & Building.Flags.Abandoned) != 0) { why = "废弃"; return true; }
            if ((fl & Building.Flags.Demolishing) != 0) { why = "正在拆"; return true; }
            if ((fl & Building.Flags.Completed) == 0) { why = "没建好"; return true; }
            if (bd.m_fireIntensity != 0) { why = "着火"; return true; }
            var info = bd.Info;
            if (info != null && info.m_buildingAI is PlayerBuildingAI && (fl & Building.Flags.Active) == 0) { why = "停运"; return true; }
            if (bd.m_productionRate == 0) { why = "产能 0"; return true; }
            return false;
        }
        // 这次停车算不算停在「停运的停车场」里（路边和自家车位不算）
        public static bool ClosedLot(Loc loc, ushort b, out string why)
        {
            why = "";
            if (!s.CloseWhenBroken || loc == Loc.Road || loc == Loc.Home || loc == Loc.OtherBld) return false;   // 0.1.3：只管官方停车场
            return OutOfService(b, out why);
        }

        // ================= 收费：VehicleManager.CreateParkedVehicle 后缀（只在 PassengerCarAI.ParkVehicle 里面、车主就是司机时） =================
        static int parkSeq;
        public static void OnParked(ushort vehicleID, uint owner, VehicleInfo info, Vector3 pos, ushort parked)
        {
            ParkCreated++;
            ushort b; var loc = Classify(pos, owner, out b);
            var cz = Singleton<CitizenManager>.instance.m_citizens.m_buffer[owner];
            bool tourist = (cz.m_flags & Citizen.Flags.Tourist) != 0; var w = cz.WealthLevel;
            float price = Price(loc), chance = loc == Loc.Road ? s.RoadChance : (price > 0 ? 100f : 0f);
            float roll = Rand() * 100f; bool hit = loc != Loc.Road || roll < s.RoadChance;
            string why = "";
            bool charge = s.Enabled && price > 0f && hit;
            if (charge && tourist && !s.ChargeTourists) { charge = false; why = "游客免收"; }
            if (!s.Enabled) why = "总开关关"; else if (price <= 0f) why = loc == Loc.Home ? "自家车位" : "价格为 0"; else if (!hit) why = "这次没抽到";
            // 0.1.1：停运的停车场一律不收费（在游客免收之后判，日志里原因写清楚是哪一种停运）
            string closedWhy; bool closed = ClosedLot(loc, b, out closedWhy);
            if (closed)
            {
                if (charge) ClosedFree++;
                charge = false; why = "停车场" + closedWhy + "，停运不收费";
            }
            int cents = charge ? Mathf.RoundToInt(price * 100f) : 0; if (cents <= 0) charge = false;
            if (charge)
            {
                // 进城市收入：和原版私家车过收费站同一栏（PassengerCarAI.EnterTollRoad 444014：Vehicles / None / Level1），
                // 经济面板「收入」里的「道路收费」（EconomyPanel 172613 IncomeRoadTollsTotal、173035 RoadTollsBarChart）
                Singleton<EconomyManager>.instance.AddResource(EconomyManager.Resource.PublicIncome, cents, ItemClass.Service.Vehicles, ItemClass.SubService.None, ItemClass.Level.Level1);
                TotalCents += cents; CentsBy[(int)loc] += cents; PaidBy[(int)loc]++;
            }
            NBy[(int)loc]++;
            int day = Today(); int k = Slot(day); dN[k, (int)loc]++; if (charge) { dPaid[k, (int)loc]++; dCents[k] += cents; }
            int cell = Cell(pos) * NL; grid[cell + (int)loc] += 1f; gAll[(int)loc] += 1f;
            int seq = ++parkSeq;
            if (s.Trace && (seq <= 20 || seq % Mathf.Max(1, (int)s.SampleEvery) == 0))
            {
                string pf = b != 0 ? (Singleton<BuildingManager>.instance.m_buildings.m_buffer[b].Info?.name ?? "") : "";
                PTrace.E("park_fee", $"\"seq\":{seq},\"loc\":{PTrace.S(LocKey[(int)loc])},\"building\":{b},\"prefab\":{PTrace.S(pf)},\"price\":{PTrace.N(price)},\"chance\":{PTrace.N(chance)},\"roll\":{PTrace.N(roll)},\"charged\":{PTrace.B(charge)},\"why_free\":{PTrace.S(why)},\"cents\":{cents},\"citizen\":{owner},\"wealth\":{PTrace.S(WealthKey(w))},\"tourist\":{PTrace.B(tourist)},\"vehicle\":{vehicleID},\"veh_info\":{PTrace.S(info != null ? info.name : "")},\"parked\":{parked},\"pos\":{PTrace.P(pos)}");
            }
            if (charge)
            {
                Float(pos + Vector3.up * 4f, "+₡" + (cents / 100f).ToString("0.#"), loc == Loc.Road ? new Color(1f, 1f, 1f) : new Color(1f, 0.85f, 0.2f));
                if (loc != Loc.Road && seq % 10 == 0) Feed($"{LocName[(int)loc]}收费 ₡{cents / 100f:0.#}（{WealthName(w)}{(tourist ? "游客" : "市民")}）", new Color(1f, 0.85f, 0.2f), pos);
            }
        }

        // ================= 反应一：少开车（ResidentAI.GetVehicleInfo 后缀） =================
        // 同一趟出行原版会多次调 GetVehicleInfo（StartPathFind 105112、SpawnVehicle 104863、PathfindFailure 98158、TransportArriveAtTarget 98854），
        // 结果必须一致，否则 SpawnVehicle 拿到 null 会把已停好的车删掉（104864–104866）。所以只在 StartPathFind 里做新决定，按「实体 + 市民 + 目的地」缓存，
        // 同一趟里其余调用沿用；12 游戏小时（32768 帧）过期。
        static readonly uint[] decCit = new uint[65536], decFrame = new uint[65536]; static readonly ushort[] decTgt = new ushort[65536]; static readonly byte[] decVal = new byte[65536];
        static int driveSeq;
        public static void DriveLess(ushort instanceID, ref CitizenInstance data, ref VehicleInfo result, bool mayDecide)
        {
            if (!Loaded || !s.Enabled || !s.DriveLess || result == null || !(result.m_vehicleAI is PassengerCarAI)) return;   // 自行车 BicycleAI、出租车 TaxiAI 不管
            if ((data.m_flags & (CitizenInstance.Flags.BorrowCar | CitizenInstance.Flags.TargetIsNode)) != 0) return;      // 借家里的车（一起出门）、目标是节点的不管
            uint c = data.m_citizen; ushort tgt = data.m_targetBuilding; if (c == 0 || tgt == 0) return;
            uint now = Singleton<SimulationManager>.instance.m_currentFrameIndex;
            if (decCit[instanceID] == c && decTgt[instanceID] == tgt && now - decFrame[instanceID] < 32768u) { if (decVal[instanceID] == 2) result = null; return; }
            if (!mayDecide) return;   // 不在出行开始（StartPathFind）里：没决定过就不拦
            decCit[instanceID] = c; decTgt[instanceID] = tgt; decFrame[instanceID] = now; decVal[instanceID] = 1;
            var bbuf = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            if ((bbuf[tgt].m_flags & Building.Flags.IncomingOutgoing) != 0) return;   // 出城不在城里停车
            if (DestHasOwnParking(tgt)) { DestOwnSkips++; return; }                  // 0.1.3：目的地自带车位，和我们无关
            var cm = Singleton<CitizenManager>.instance; var cz = cm.m_citizens.m_buffer[c];
            Vector3 here = data.GetLastFramePosition(); if (here == Vector3.zero && data.m_sourceBuilding != 0) here = bbuf[data.m_sourceBuilding].m_position;
            ushort pv = cz.m_parkedVehicle;
            if (pv != 0 && (Singleton<VehicleManager>.instance.m_parkedVehicles.m_buffer[pv].m_position - here).sqrMagnitude > 150f * 150f) return;   // 车停在别处：不拦，免得把车扔在外面
            float samples; float fee = ExpectedFee(bbuf[tgt].m_position, out samples);
            DriveChecks++;
            if (fee <= 0f) return;
            var w = cz.WealthLevel; float p = Prob(fee, w, s.DriveLessPct, s.DriveLessMax), u = Rand();
            if (u >= p) return;
            decVal[instanceID] = 2; result = null; DriveAvoid++; dDrive[Slot(Today())]++;
            int seq = ++driveSeq;
            if (s.Trace && (seq <= 20 || seq % Mathf.Max(1, (int)s.AvoidSampleEvery) == 0))
                PTrace.E("avoid", $"\"kind\":\"drive_less\",\"seq\":{seq},\"citizen\":{c},\"wealth\":{PTrace.S(WealthKey(w))},\"target\":{tgt},\"target_prefab\":{PTrace.S(bbuf[tgt].Info?.name ?? "")},\"expected_fee\":{PTrace.N(fee)},\"fee_samples\":{PTrace.N(samples)},\"p\":{PTrace.N(p)},\"u\":{PTrace.N(u)},\"pct_per_yuan\":{PTrace.N(s.DriveLessPct)},\"wealth_factor\":{PTrace.N(WealthFactor(w))},\"cap\":{PTrace.N(s.DriveLessMax)},\"had_parked_car\":{PTrace.B(pv != 0)},\"pos\":{PTrace.P(here)}");
            Float(here + Vector3.up * 3f, "嫌停车贵，不开车", new Color(1f, 0.6f, 0.2f));
            if (seq % 5 == 1) Feed($"{WealthName(w)}市民嫌停车贵（预期 ₡{fee:0.#}），这趟不开车", new Color(1f, 0.6f, 0.2f), here);
        }

        // ================= 反应二：停远一点（找车位时跳过贵的） =================
        // 上下文只在两处打开：原版 PassengerCarAI.FindParkingSpace（443593，由 ParkVehicle 443502 调；TM:PE 关着高级停车 AI 或没有预定车位时，
        // 它的 VanillaFindParkingSpaceWithoutRestrictions 41440 也走这里），以及 TM:PE 出发时的 AdvancedParkingManager.FindParkingSpaceForCitizen（40979，vehicleId == 0 的那次 44448）。
        // 一次搜索只掷一次骰子 u：某车位比「更便宜的替代」贵 Δ 元，几率 p(Δ) > u 就跳过。原版搜索里全被跳过时，补丁会关掉跳过再搜一次（照停贵的）。
        [ThreadStatic] static int avDepth; [ThreadStatic] static bool avOn, avNoRej; [ThreadStatic] static float avU, avLastFee, avLastP; [ThreadStatic] static Citizen.Wealth avW;
        [ThreadStatic] static uint avCit; [ThreadStatic] static int avRejLot, avRejRoad; [ThreadStatic] static ushort avLastB; [ThreadStatic] static byte avSrc; [ThreadStatic] static Vector3 avPos;
        public static int AvDepth => avDepth;
        public static bool AvBegin(uint citizen, byte src, Vector3 refPos)
        {
            avDepth++; if (avDepth != 1) return false;
            avOn = Loaded && s.Enabled && s.ParkFarther && citizen != 0; avNoRej = false;
            if (avOn && DestHasOwnParking(DestOf(citizen))) { avOn = false; DestOwnSkips++; }   // 0.1.3：目的地自带车位，不让他停远、不飘字 avRejLot = avRejRoad = 0; avLastB = 0; avLastFee = avLastP = 0; avSrc = src; avPos = refPos; avCit = citizen;
            if (!avOn) return false;
            avU = Rand(); avW = Singleton<CitizenManager>.instance.m_citizens.m_buffer[citizen].WealthLevel; FartherSearch++;
            return true;
        }
        public static bool AvRejected => avOn && avRejLot + avRejRoad > 0;
        public static void AvSetNoReject(bool v) { avNoRej = v; }
        public static void AvIncDepth() { avDepth++; }
        public static void AvDecDepth() { avDepth--; }
        static int farSeq;
        public static void AvEnd(bool found, bool fallback)
        {
            avDepth--; if (avDepth > 0) return; avDepth = 0;
            if (avOn && avRejLot + avRejRoad > 0)
            {
                if (fallback) FartherFallback++; else if (found) { FartherMoved++; dFar[Slot(Today())]++; }
                int seq = ++farSeq;
                if (s.Trace && (seq <= 20 || seq % Mathf.Max(1, (int)s.AvoidSampleEvery) == 0))
                    PTrace.E("avoid", $"\"kind\":\"park_farther\",\"seq\":{seq},\"src\":{PTrace.S(avSrc == 2 ? "tmpe_find_for_citizen" : "vanilla_find_parking_space")},\"citizen\":{avCit},\"wealth\":{PTrace.S(WealthKey(avW))},\"u\":{PTrace.N(avU)},\"skipped_lots\":{avRejLot},\"skipped_roadside\":{avRejRoad},\"last_skipped_building\":{avLastB},\"last_delta_fee\":{PTrace.N(avLastFee)},\"last_p\":{PTrace.N(avLastP)},\"pct_per_yuan\":{PTrace.N(s.FartherPct)},\"cap\":{PTrace.N(s.FartherMax)},\"found_other\":{PTrace.B(found && !fallback)},\"fallback_paid_anyway\":{PTrace.B(fallback)},\"pos\":{PTrace.P(avPos)}");
                if (found && !fallback && avLastB != 0)
                {
                    var bbuf = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
                    // 0.1.2：飘字前再核一次这栋楼还在不在、是不是已经成了废墟/停运（决定和画字之间隔着寻路，这中间楼可能被灾难夷平或被推掉）
                    if ((bbuf[avLastB].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) { avOn = false; return; }
                    string nowWhy; bool nowClosed = OutOfService(avLastB, out nowWhy);
                    Vector3 bp = bbuf[avLastB].m_position;
                    // 跳过的原因分两种——真嫌贵（多花 ₡n），和停车场停运（水淹/夷平/损毁，费用差 0）
                    bool pricey = avLastFee > 0.001f && !nowClosed;
                    Float(bp + Vector3.up * 6f, pricey ? "嫌贵，去别处停" : $"停车场{(nowClosed ? nowWhy : "停运")}，去别处停", pricey ? new Color(0.4f, 0.9f, 1f) : new Color(0.75f, 0.75f, 0.8f));
                    if (seq % 5 == 1)
                    {
                        if (pricey) Feed($"{WealthName(avW)}司机嫌停车场贵（多 ₡{avLastFee:0.#}），去附近便宜的车位", new Color(0.4f, 0.9f, 1f), bp);
                        else Feed($"停车场{(nowClosed ? nowWhy : "停运")}，司机去附近别的车位", new Color(0.75f, 0.75f, 0.8f), bp);
                    }
                }
            }
            avOn = false;
        }
        public static bool RejectBuilding(ushort homeID, ushort b)
        {
            if (!avOn || avNoRej || b == 0 || b == homeID) return false;
            // 0.1.2（用户 12-27：「那停车场都被破坏了、都夷为平地了，怎么上面还能弹出『太贵』」）：
            //   建筑已经不在了（没有 Created 或已 Deleted，编号会被回收给别人）就当它不存在，既不判价也不记成「最后跳过的那栋」，免得在废墟/空地上飘字
            var buf0 = Singleton<BuildingManager>.instance.m_buildings.m_buffer;
            if ((buf0[b].m_flags & (Building.Flags.Created | Building.Flags.Deleted)) != Building.Flags.Created) return false;
            var loc = BuildingLoc(b, avCit); if (loc == Loc.Home) return false;
            // 0.1.1：停运的停车场（水淹/损毁/废弃/断电断水…）直接跳过——淹了就别往里停，也不是「嫌贵」。
            //   原版那次搜索要是全被跳过，补丁本来就会关掉跳过再搜一次，不会出现没地方停车
            string cw;
            if (loc == Loc.OtherBld) return false;   // 0.1.3：楼里自带的车位不判价、不判停运、不飘字
            if (s.CloseWhenBroken && OutOfService(b, out cw)) { avRejLot++; avLastB = b; avLastFee = 0f; avLastP = 1f; ClosedSkip++; return true; }
            float alt = Mathf.Min(Expected(Loc.Road), 0f);   // 最常见的替代：路边（按几率打折）或免费的楼里自带车位
            float d = Price(loc) - alt; if (d <= 0f) return false;
            float p = Prob(d, avW, s.FartherPct, s.FartherMax);
            if (avU >= p) return false;
            avRejLot++; avLastB = b; avLastFee = d; avLastP = p; FartherRejLot++; return true;
        }
        public static bool RejectRoad()
        {
            if (!avOn || avNoRej) return false;
            float d = Expected(Loc.Road); if (d <= 0f) return false;
            float p = Prob(d, avW, s.FartherPct, s.FartherMax);
            if (avU >= p) return false;
            avRejRoad++; if (avLastB == 0) { avLastFee = d; avLastP = p; } FartherRejRoad++; return true;
        }

        // ================= TM:PE 状态（反射读，读不到就写「未知」） =================
        public static bool TmpePresent, TmpeEnabled; public static string TmpeVersion = "", TmpeParkingAI = "未知";
        public static Assembly TmpeAsm;
        public static void DetectTmpe()
        {
            TmpePresent = TmpeEnabled = false; TmpeAsm = null;
            try
            {
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) { try { if (a.GetName().Name == "TrafficManager") { TmpeAsm = a; TmpeVersion = a.GetName().Version.ToString(); } } catch { } }
                foreach (var pi in PluginManager.instance.GetPluginsInfo())
                {
                    try { if (pi != null && !string.IsNullOrEmpty(pi.modPath) && File.Exists(Path.Combine(pi.modPath, "TrafficManager.dll"))) { TmpePresent = true; TmpeEnabled |= pi.isEnabled; } } catch { }
                }
            }
            catch (Exception e) { Err("检测 TM:PE", e); }
            ReadParkingAI();
        }
        // TM:PE 的开关在 TrafficManager.State.SavedGameOptions.Instance.parkingAI（tmpe 29453/29525/29583）
        public static void ReadParkingAI()
        {
            try
            {
                if (TmpeAsm == null || !TmpeEnabled) { TmpeParkingAI = TmpePresent ? "TM:PE 未启用" : "没装 TM:PE"; return; }
                var t = TmpeAsm.GetType("TrafficManager.State.SavedGameOptions"); var pi = t?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                var inst = pi?.GetValue(null, null); var f = t?.GetField("parkingAI", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                TmpeParkingAI = inst == null || f == null ? "未知" : ((bool)f.GetValue(inst) ? "开" : "关");
            }
            catch { TmpeParkingAI = "未知"; }
        }

        // ================= 事件播报与飘字（模拟线程写，UI 用 TryEnter 读，不等锁） =================
        public struct Ev { public string When, Text; public Color Col; public Vector3 Pos; }
        public struct Fx { public Vector3 Pos; public string Text; public Color Col; public float T0; }
        public static readonly object UiLock = new object();
        public static readonly List<Ev> Events = new List<Ev>(); public static readonly List<Fx> Floats = new List<Fx>();
        public static void Feed(string text, Color col, Vector3 pos)
        {
            if (!s.Feed) return;
            string when = ""; try { float h = Singleton<SimulationManager>.instance.m_currentDayTimeHour; when = ((int)h).ToString("00") + ":" + ((int)((h % 1f) * 60)).ToString("00"); } catch { }
            lock (UiLock) { Events.Add(new Ev { When = when, Text = text, Col = col, Pos = pos }); if (Events.Count > 30) Events.RemoveAt(0); }
        }
        public static void Float(Vector3 pos, string text, Color col)
        {
            if (!s.FloatText) return;
            lock (UiLock) { Floats.Add(new Fx { Pos = pos, Text = text, Col = col, T0 = Now }); if (Floats.Count > 200) Floats.RemoveRange(0, Floats.Count - 200); }
        }

        public static void Err(string where, Exception e)
        {
            Errors++;
            if (Errors <= 10) { Debug.LogError("[ParkingFee] " + where + " 异常（交还原版）: " + e); PTrace.E("log", $"\"level\":\"error\",\"where\":{PTrace.S(where)},\"msg\":{PTrace.S(e.ToString())}"); }
        }

        public static void Reset()
        {
            TotalCents = 0; for (int l = 0; l < NL; l++) { CentsBy[l] = 0; NBy[l] = 0; PaidBy[l] = 0; gAll[l] = 0; }
            Array.Clear(grid, 0, grid.Length); Array.Clear(dKey, 0, R); Array.Clear(dCents, 0, R); Array.Clear(dN, 0, dN.Length); Array.Clear(dPaid, 0, dPaid.Length); Array.Clear(dDrive, 0, R); Array.Clear(dFar, 0, R);
            Array.Clear(decCit, 0, decCit.Length); Array.Clear(decVal, 0, decVal.Length);
            ParkCtx = ParkCreated = SpawnOutside = OwnerMismatch = Errors = 0; DriveChecks = DriveAvoid = FartherSearch = FartherRejLot = FartherRejRoad = FartherMoved = FartherFallback = 0;
            parkSeq = driveSeq = farSeq = 0; lastDecayDay = int.MinValue;
            lock (UiLock) { Events.Clear(); Floats.Clear(); }
        }

        public static string Summary()
        {
            var t = Sum(1); var wk = Sum(7);
            return $"[ParkingFee] 诊断：累计收入 ₡{TotalCents / 100f:0.#}（今日 ₡{t.Cents / 100f:0.#}，近 7 天 ₡{wk.Cents / 100f:0.#}）；停车 {ParkCreated} 次（路边 {NBy[0]}/收 {PaidBy[0]}，小 {NBy[1]}，大 {NBy[2]}，多层 {NBy[3]}，其他停车场 {NBy[4]}，其他建筑 {NBy[5]}，自家 {NBy[6]}）；" +
                   $"ParkVehicle 上下文 {ParkCtx}，上下文外生成停车 {SpawnOutside}，车主不符 {OwnerMismatch}；少开车 {DriveAvoid}/{DriveChecks}；停远一点 搜索 {FartherSearch}、跳过停车场 {FartherRejLot}、跳过路边 {FartherRejRoad}、停运跳过 {ClosedSkip}、停运免收 {ClosedFree}、目的地自带车位不管 {DestOwnSkips}、换到别处 {FartherMoved}、照停 {FartherFallback}；TM:PE 高级停车 AI {TmpeParkingAI}；异常 {Errors}";
        }
        public static string HeartbeatFields()
        {
            var t = Sum(1);
            var sb = new StringBuilder(); for (int l = 0; l < NL; l++) { if (sb.Length > 0) sb.Append(','); sb.Append(PTrace.S(LocKey[l])).Append(":[").Append(NBy[l]).Append(',').Append(PaidBy[l]).Append(',').Append(PTrace.N(CentsBy[l] / 100f)).Append(']'); }
            return $"\"income_total\":{PTrace.N(TotalCents / 100f)},\"income_today\":{PTrace.N(t.Cents / 100f)},\"by_loc_n_paid_yuan\":{{{sb}}},\"park_ctx\":{ParkCtx},\"parked_in_ctx\":{ParkCreated},\"spawn_outside_ctx\":{SpawnOutside},\"owner_mismatch\":{OwnerMismatch}," +
                   $"\"drive_checks\":{DriveChecks},\"drive_less\":{DriveAvoid},\"farther_search\":{FartherSearch},\"farther_skip_lot\":{FartherRejLot},\"farther_skip_road\":{FartherRejRoad},\"farther_moved\":{FartherMoved},\"farther_fallback\":{FartherFallback},\"lots_modified\":{ModArr.Length},\"tmpe_parking_ai\":{PTrace.S(TmpeParkingAI)},\"errors\":{Errors}";
        }
    }
}
