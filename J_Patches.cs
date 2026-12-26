// Harmony 补丁（签名、参数名都在反编译 _ALL.cs 里核过，行号写在每条旁边；selfcheck 再按反射核一次）
//
// 【收费挂点】
//   PassengerCarAI.ParkVehicle(ushort vehicleID, ref Vehicle vehicleData, PathUnit.Position pathPos, uint nextPath, int nextPositionIndex, out byte segmentOffset)（443442）
//     前缀 Priority.First 只记「现在是哪辆私家车、司机是谁」（找司机照原版 443449–443473），后缀清掉。不改原版逻辑。
//     TM:PE 11.9.4 的 ParkVehiclePatch（tmpe 34120–34163）是前缀 return false 整段替换，改调 VehicleBehaviorManager.ParkPassengerCar（39117）。
//     我们的前缀优先级 First（800）排在它（默认 400）前面先跑；后缀不管前缀返回什么都会跑，所以 TM:PE 开没开高级停车 AI，上下文都在。
//   VehicleManager.CreateParkedVehicle(out ushort parked, ref Randomizer r, VehicleInfo info, Vector3 position, Quaternion rotation, uint ownerCitizen)（466830）
//     后缀：真正把车「停下」的落地方法。原版只在 ParkVehicle 里调（443502）；TM:PE 停车也调它（39197），TM:PE 没补它。
//     TM:PE 另外在出门前「给没车的人在家附近变一辆车」（41071 / 41103）和换电车（41130）时也调它——这些不在 ParkVehicle 上下文里，不收费，计入 spawn_outside_ctx。
// 【少开车】ResidentAI.GetVehicleInfo(ushort instanceID, ref CitizenInstance citizenData, bool forceProbability, out VehicleInfo trailer)（105138）后缀。
//     只在 ResidentAI.StartPathFind(ushort instanceID, ref CitizenInstance citizenData)（105064，出行开始时调 GetVehicleInfo 105112）里面做新决定；
//     别处（SpawnVehicle 104863 等）只沿用已做的决定——读档前就已上路、没决定过的人不拦，否则 SpawnVehicle 拿到 null 会删掉他已停好的车（104864–104866）。
//     TM:PE 没补 ResidentAI 这个 2 参数的 StartPathFind（它换掉的是 CitizenAI 带 vehicleInfo 的 7 参数版，tmpe 34907–34923，那时 vehicleInfo 已经算好传进去了）。
//     TM:PE 的 GetVehicleInfoPatch（tmpe 35160–35286）是前缀 return false 替换；后缀照样跑，改 __result 对两边都有效。
// 【停远一点】PassengerCarAI.FindParkingSpace（443593，私有静态）前缀+后缀开关上下文、全被跳过时兜底重搜；
//     PassengerCarAI.FindParkingSpaceBuilding 按楼的那个重载（443661）前缀跳过贵的停车场；FindParkingSpaceRoadSide（443830）前缀跳过路边。
//     TM:PE 通过委托调这三个原版方法（tmpe 40347–40349、41234、41382、41440），Harmony 改的是方法本体，委托调用一样会进补丁。
//     TM:PE 开着高级停车 AI 时，出门就先订好目的地附近的车位（AdvancedParkingManager.FindParkingSpaceForCitizen 40979，调用处 44448，vehicleId = 0），
//     读档后另外补它（ApplyTmpe，按名字反射找，找不到只写日志）：前缀开上下文、后缀关；按楼找车位的 FindParkingSpacePropAtBuilding（41317）前缀跳过贵的。
//     在路上重新找车位（39391，vehicleId ≠ 0）和停到订好的车位（39173 / 39180）都不跳过，免得 TM:PE 停车失败计数。
// 【停车场改属性】ParkBuildingAI.RequireRoadAccess()（56449）后缀：游客位改 0 后仍要求连路，和改之前一样。
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using ColossalFramework;
using HarmonyLib;
using UnityEngine;

namespace ParkingFee
{
    static class Patches
    {
        const string Id = "kiro.parkingfee";
        static bool done, tmpeDone;
        public static int Ok, Fail, TmpeOk, TmpeFail;
        public static readonly List<string> Failed = new List<string>();
        static readonly List<KeyValuePair<string, MethodBase>> patched = new List<KeyValuePair<string, MethodBase>>();
        static MethodInfo fpsMethod;
        const BindingFlags BF = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        public static void Apply()
        {
            if (done) return;
            var h = new Harmony(Id); Ok = Fail = 0; Failed.Clear(); patched.Clear();
            void P(Type t, string name, Type[] args, string method)
            {
                try
                {
                    var m = args == null ? t.GetMethod(name, BF) : t.GetMethod(name, BF, null, args, null);
                    if (m == null) throw new Exception("找不到方法");
                    var hm = new HarmonyMethod(typeof(Patches).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic));
                    if (method.EndsWith("Prefix")) { hm.priority = Priority.First; h.Patch(m, hm); } else h.Patch(m, null, hm);
                    Ok++; patched.Add(new KeyValuePair<string, MethodBase>(t.Name + "." + name, m));
                    if (t == typeof(PassengerCarAI) && name == "FindParkingSpace") fpsMethod = m;
                }
                catch (Exception e) { Fail++; Failed.Add(t.Name + "." + name + "←" + method); Debug.LogWarning($"[ParkingFee] 补丁失败 {t.Name}.{name}: {e.Message}"); }
            }
            var park = new[] { typeof(ushort), typeof(Vehicle).MakeByRefType(), typeof(PathUnit.Position), typeof(uint), typeof(int), typeof(byte).MakeByRefType() };
            P(typeof(PassengerCarAI), "ParkVehicle", park, nameof(ParkPrefix));
            P(typeof(PassengerCarAI), "ParkVehicle", park, nameof(ParkPostfix));
            var create = new[] { typeof(ushort).MakeByRefType(), typeof(ColossalFramework.Math.Randomizer).MakeByRefType(), typeof(VehicleInfo), typeof(Vector3), typeof(Quaternion), typeof(uint) };
            P(typeof(VehicleManager), "CreateParkedVehicle", create, nameof(CreatePostfix));
            var vinfo = new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType(), typeof(bool), typeof(VehicleInfo).MakeByRefType() };
            P(typeof(ResidentAI), "GetVehicleInfo", vinfo, nameof(VInfoPostfix));
            var spf = new[] { typeof(ushort), typeof(CitizenInstance).MakeByRefType() };
            P(typeof(ResidentAI), "StartPathFind", spf, nameof(SpfPrefix));
            P(typeof(ResidentAI), "StartPathFind", spf, nameof(SpfPostfix));
            var fps = new[] { typeof(bool), typeof(ushort), typeof(Vector3), typeof(Vector3), typeof(ushort), typeof(float), typeof(float), typeof(Vector3).MakeByRefType(), typeof(Quaternion).MakeByRefType(), typeof(float).MakeByRefType() };
            P(typeof(PassengerCarAI), "FindParkingSpace", fps, nameof(FpsPrefix));
            P(typeof(PassengerCarAI), "FindParkingSpace", fps, nameof(FpsPostfix));
            var fsb = new[] { typeof(bool), typeof(ushort), typeof(ushort), typeof(ushort), typeof(Building).MakeByRefType(), typeof(Vector3), typeof(float), typeof(float), typeof(float).MakeByRefType(), typeof(Vector3).MakeByRefType(), typeof(Quaternion).MakeByRefType() };
            P(typeof(PassengerCarAI), "FindParkingSpaceBuilding", fsb, nameof(FsbPrefix));
            var road = new[] { typeof(ushort), typeof(ushort), typeof(Vector3), typeof(float), typeof(float), typeof(Vector3).MakeByRefType(), typeof(Quaternion).MakeByRefType(), typeof(float).MakeByRefType() };
            P(typeof(PassengerCarAI), "FindParkingSpaceRoadSide", road, nameof(RoadPrefix));
            P(typeof(ParkBuildingAI), "RequireRoadAccess", null, nameof(RoadAccessPostfix));
            done = true;
            Debug.Log($"[ParkingFee] Patching result: {(Fail == 0 ? "Success" : "Partial")}，成功 {Ok}，失败 {Fail}");
        }

        // TM:PE 的两个方法：读档后才补（那时 TM:PE 已加载、能判断是否启用）。按名字找，签名对不上就放弃，只影响 TM:PE 高级停车 AI 下的「停远一点」
        public static void ApplyTmpe()
        {
            if (tmpeDone || !done) return; tmpeDone = true; TmpeOk = TmpeFail = 0;
            if (PF.TmpeAsm == null || !PF.TmpeEnabled) { Debug.Log("[ParkingFee] 没有启用 TM:PE，不补它的找车位方法"); return; }
            var h = new Harmony(Id);
            void T(string type, string name, string method, params string[] needParams)
            {
                try
                {
                    var t = PF.TmpeAsm.GetType(type); if (t == null) throw new Exception("找不到类型 " + type);
                    MethodInfo m = null;
                    foreach (var x in t.GetMethods(BF))
                    {
                        if (x.Name != name) continue; var have = new HashSet<string>(); foreach (var p in x.GetParameters()) have.Add(p.Name);
                        bool ok = true; foreach (var n in needParams) if (!have.Contains(n)) ok = false;
                        if (ok) { m = x; break; }
                    }
                    if (m == null) throw new Exception("找不到带参数 " + string.Join(",", needParams) + " 的 " + name);
                    var hm = new HarmonyMethod(typeof(Patches).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic));
                    if (method.EndsWith("Prefix")) { hm.priority = Priority.First; h.Patch(m, hm); } else h.Patch(m, null, hm);
                    TmpeOk++; patched.Add(new KeyValuePair<string, MethodBase>("TMPE." + t.Name + "." + name, m));
                }
                catch (Exception e) { TmpeFail++; Failed.Add("TMPE." + name + "←" + method); Debug.LogWarning($"[ParkingFee] TM:PE 补丁失败 {name}: {e.Message}（只影响 TM:PE 高级停车 AI 下的「停远一点」）"); }
            }
            const string APM = "TrafficManager.Manager.Impl.AdvancedParkingManager";
            T(APM, "FindParkingSpaceForCitizen", nameof(TmFindPrefix), "endPos", "driverInstance", "vehicleId");
            T(APM, "FindParkingSpaceForCitizen", nameof(TmFindPostfix), "endPos", "driverInstance", "vehicleId");
            T(APM, "FindParkingSpacePropAtBuilding", nameof(TmPropPrefix), "homeId", "buildingId", "parkPos", "parkRot", "parkOffset");
            Debug.Log($"[ParkingFee] TM:PE 补丁：成功 {TmpeOk}，失败 {TmpeFail}");
        }

        public static void Remove() { if (done) { new Harmony(Id).UnpatchAll(Id); done = false; tmpeDone = false; } }

        // 我们补的每个方法上，还有哪些别的模组也补了（写进 session_start，排查兼容用）
        public static string OwnersJson()
        {
            var sb = new StringBuilder();
            try
            {
                foreach (var kv in patched)
                {
                    var info = Harmony.GetPatchInfo(kv.Value); if (info == null) continue;
                    var o = new List<string>();
                    foreach (var p in info.Prefixes) if (p.owner != Id) o.Add("prefix:" + p.owner + "@" + p.priority);
                    foreach (var p in info.Postfixes) if (p.owner != Id) o.Add("postfix:" + p.owner);
                    foreach (var p in info.Transpilers) if (p.owner != Id) o.Add("transpiler:" + p.owner);
                    if (sb.Length > 0) sb.Append(',');
                    sb.Append(PTrace.S(kv.Key)).Append(":[");
                    for (int i = 0; i < o.Count; i++) { if (i > 0) sb.Append(','); sb.Append(PTrace.S(o[i])); }
                    sb.Append(']');
                }
            }
            catch (Exception e) { return "{\"error\":" + PTrace.S(e.Message) + "}"; }
            return "{" + sb + "}";
        }
        public static string FailedJson() { var sb = new StringBuilder(); foreach (var f in Failed) { if (sb.Length > 0) sb.Append(','); sb.Append(PTrace.S(f)); } return "[" + sb + "]"; }

        // ---------- ParkVehicle 上下文（ThreadStatic：模拟线程和寻路线程互不干扰） ----------
        [ThreadStatic] static bool ctxOn; [ThreadStatic] static ushort ctxVeh; [ThreadStatic] static uint ctxCit;
        static void ParkPrefix(ushort vehicleID, ref Vehicle vehicleData)
        {
            ctxOn = false;
            if (!PF.Loaded) return;
            try
            {
                var cm = Singleton<CitizenManager>.instance; uint unit = vehicleData.m_citizenUnits, driver = 0; int guard = 0;
                while (unit != 0 && driver == 0 && guard++ < 524288)
                {
                    for (int i = 0; i < 5; i++)
                    {
                        uint c = cm.m_units.m_buffer[unit].GetCitizen(i); if (c == 0) continue;
                        ushort inst = cm.m_citizens.m_buffer[c].m_instance;
                        if (inst != 0) { driver = cm.m_instances.m_buffer[inst].m_citizen; break; }
                    }
                    unit = cm.m_units.m_buffer[unit].m_nextUnit;
                }
                if (driver == 0) return;
                ctxOn = true; ctxVeh = vehicleID; ctxCit = driver; PF.ParkCtx++;
            }
            catch (Exception e) { PF.Err("ParkVehicle 前缀", e); }
        }
        static void ParkPostfix() { ctxOn = false; }

        static void CreatePostfix(bool __result, ref ushort parked, VehicleInfo info, Vector3 position, uint ownerCitizen)
        {
            if (!__result || !PF.Loaded) return;
            if (!ctxOn) { PF.SpawnOutside++; return; }
            if (ownerCitizen == 0 || ownerCitizen != ctxCit) { PF.OwnerMismatch++; return; }
            try { PF.OnParked(ctxVeh, ownerCitizen, info, position, parked); }
            catch (Exception e) { PF.Err("停车收费", e); }
        }

        [ThreadStatic] static bool inSpf;   // ResidentAI.StartPathFind 不递归调自己（105064 里调的是 7 参数版），用开关就够
        static void SpfPrefix() { inSpf = true; }
        static void SpfPostfix() { inSpf = false; }
        static void VInfoPostfix(ushort instanceID, ref CitizenInstance citizenData, bool forceProbability, ref VehicleInfo __result)
        {
            if (forceProbability || !PF.Loaded) return;
            try { PF.DriveLess(instanceID, ref citizenData, ref __result, inSpf); }
            catch (Exception e) { PF.Err("少开车判定", e); }
        }

        // ---------- 停远一点：原版 ----------
        static void FpsPrefix(Vector3 refPos)
        {
            try { PF.AvBegin(ctxOn ? ctxCit : 0u, 1, refPos); } catch (Exception e) { PF.Err("停远一点前缀", e); }
        }
        static void FpsPostfix(ref bool __result, bool isElectric, ushort homeID, Vector3 refPos, Vector3 searchDir, ushort segment, float width, float length, ref Vector3 parkPos, ref Quaternion parkRot, ref float parkOffset)
        {
            bool fallback = false;
            try
            {
                // 全被跳过、什么都没找到：关掉跳过再搜一次（照停贵的）。走补丁后的方法：里层前缀把深度加到 2、后缀减回 1，不会再进这里
                if (PF.AvDepth == 1 && !__result && PF.AvRejected && fpsMethod != null)
                {
                    PF.AvSetNoReject(true);
                    var args = new object[] { isElectric, homeID, refPos, searchDir, segment, width, length, Vector3.zero, Quaternion.identity, 0f };
                    bool r = (bool)fpsMethod.Invoke(null, args);
                    if (r) { __result = true; parkPos = (Vector3)args[7]; parkRot = (Quaternion)args[8]; parkOffset = (float)args[9]; }
                    fallback = true;
                }
            }
            catch (Exception e) { PF.Err("停远一点兜底重搜", e); }
            try { PF.AvEnd(__result, fallback); } catch (Exception e) { PF.Err("停远一点后缀", e); }
        }
        static bool FsbPrefix(ushort homeID, ushort buildingID, ref bool __result)
        {
            try { if (PF.RejectBuilding(homeID, buildingID)) { __result = false; return false; } }
            catch (Exception e) { PF.Err("跳过停车场", e); }
            return true;
        }
        static bool RoadPrefix(ushort ignoreParked, ref bool __result, ref Vector3 parkPos, ref Quaternion parkRot, ref float parkOffset)
        {
            if (ignoreParked != 0) return true;   // 挪已停的车（UpdateParkedVehicle 443565）不管
            try { if (PF.RejectRoad()) { __result = false; parkPos = Vector3.zero; parkRot = Quaternion.identity; parkOffset = -1f; return false; } }
            catch (Exception e) { PF.Err("跳过路边", e); }
            return true;
        }

        // ---------- 停远一点：TM:PE 高级停车 AI ----------
        static void TmFindPrefix(Vector3 endPos, ref CitizenInstance driverInstance, ushort vehicleId)
        {
            try { PF.AvBegin(vehicleId == 0 && PF.Loaded ? driverInstance.m_citizen : 0u, 2, endPos); } catch (Exception e) { PF.Err("TM:PE 找车位前缀", e); }
        }
        static void TmFindPostfix(bool __result)
        {
            try { PF.AvEnd(__result, false); } catch (Exception e) { PF.Err("TM:PE 找车位后缀", e); }
        }
        static bool TmPropPrefix(ushort homeId, ushort buildingId, ref bool __result, ref Vector3 parkPos, ref Quaternion parkRot, ref float parkOffset)
        {
            try { if (PF.RejectBuilding(homeId, buildingId)) { __result = false; parkPos = Vector3.zero; parkRot = Quaternion.identity; parkOffset = -1f; return false; } }
            catch (Exception e) { PF.Err("TM:PE 跳过停车场", e); }
            return true;
        }

        // ---------- 停车场改属性：保持原版连路判定 ----------
        static void RoadAccessPostfix(ParkBuildingAI __instance, ref bool __result)
        {
            if (!__result && PF.IsModifiedLot(__instance)) __result = true;
        }
    }
}
