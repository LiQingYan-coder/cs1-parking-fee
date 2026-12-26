// 游戏挂钩：读档/退出、模拟线程逐帧、主线程快捷键与心跳。
// 统计不存档：读档后从零开始（城市收入本身已经进了游戏的账，跟存档走）。停车场游客位只改内存里的 prefab，不写存档；退出时恢复。
using System;
using ColossalFramework;
using ColossalFramework.UI;
using ICities;
using UnityEngine;

namespace ParkingFee
{
    public class Loading : LoadingExtensionBase
    {
        public override void OnLevelLoaded(LoadMode mode)
        {
            if (mode != LoadMode.LoadGame && mode != LoadMode.NewGame && mode != LoadMode.NewGameFromScenario) return;
            PF.Reset();
            PTrace.Open();
            try { PF.DetectTmpe(); } catch (Exception e) { PF.Err("检测 TM:PE", e); }
            try { Patches.ApplyTmpe(); } catch (Exception e) { PF.Err("补 TM:PE", e); }
            try { PF.ScanPrefabs(); } catch (Exception e) { PF.Err("识别停车场", e); }
            PF.Loaded = true;
            try { PF.ApplyLots(Settings.I.Enabled && Settings.I.LotsNoVisitors, "读档"); } catch (Exception e) { PF.Err("停车场改属性", e); }
            var sm = Singleton<SimulationManager>.instance;
            PTrace.E("session_start", $"\"version\":{PTrace.S(PF.Version)},\"mode\":{PTrace.S(mode.ToString())},\"patch_ok\":{Patches.Ok},\"patch_fail\":{Patches.Fail},\"tmpe_patch_ok\":{Patches.TmpeOk},\"tmpe_patch_fail\":{Patches.TmpeFail},\"patch_failed\":{Patches.FailedJson()}," +
                $"\"tmpe\":{{\"present\":{PTrace.B(PF.TmpePresent)},\"enabled\":{PTrace.B(PF.TmpeEnabled)},\"version\":{PTrace.S(PF.TmpeVersion)},\"parking_ai\":{PTrace.S(PF.TmpeParkingAI)}}},\"other_patches_on_our_targets\":{Patches.OwnersJson()}," +
                $"\"income_column\":\"EconomyPanel 收入 → 道路收费（Service.Vehicles / Level1）\",\"game_date\":{PTrace.S(sm.m_currentGameTime.ToString("yyyy-MM-dd"))}");
            PTrace.SettingsAll();
            PF.TraceLots();
            PPanel.Create();
            Debug.Log($"[ParkingFee] {PF.Version} 已就绪。TM:PE：{(PF.TmpeEnabled ? "启用 " + PF.TmpeVersion : PF.TmpePresent ? "装了没启用" : "没装")}，高级停车 AI：{PF.TmpeParkingAI}。Ctrl+Shift+P 开关面板");
            Threading.NextBeat = 0f; Threading.ResetAnomalies();
        }
        public override void OnLevelUnloading()
        {
            try { PF.ApplyLots(false, "退出存档", false); } catch (Exception e) { PF.Err("恢复停车场游客位", e); }
            PTrace.E("session_end", PF.HeartbeatFields()); PTrace.Close();
            PF.Loaded = false; PPanel.Destroy(); PF.Reset();
        }
    }

    public class Threading : ThreadingExtensionBase
    {
        public static float NextBeat; static bool anomCtx, anomOwner;
        public static void ResetAnomalies() { anomCtx = anomOwner = false; }
        public override void OnAfterSimulationFrame()
        {
            if (!PF.Loaded) return;
            if ((Singleton<SimulationManager>.instance.m_currentFrameIndex & 255) == 0) { try { PF.SimTick(); } catch (Exception e) { PF.Err("模拟线程小结", e); } }
        }
        public override void OnUpdate(float realTimeDelta, float simulationTimeDelta)
        {
            if (!PF.Loaded) return;
            PTrace.Tick();
            if (Time.realtimeSinceStartup >= NextBeat)
            {
                bool first = NextBeat == 0f;
                NextBeat = Time.realtimeSinceStartup + Mathf.Max(10f, Settings.I.HeartbeatSec);
                if (!first)
                {
                    string old = PF.TmpeParkingAI; PF.ReadParkingAI();
                    if (old != PF.TmpeParkingAI) PTrace.E("tmpe_parking_ai_change", $"\"old\":{PTrace.S(old)},\"new\":{PTrace.S(PF.TmpeParkingAI)}");
                    PTrace.E("heartbeat", PF.HeartbeatFields());
                    if (Settings.I.DiagLog) Debug.Log(PF.Summary());
                    // 自查：一直有私家车在停，却从没在 ParkVehicle 上下文里落地过 → 收费挂点可能被别的模组绕开了
                    if (!anomCtx && PF.ParkCtx > 200 && PF.ParkCreated == 0 && (anomCtx = true)) PTrace.E("anomaly", $"\"kind\":\"park_ctx_no_create\",\"park_ctx\":{PF.ParkCtx},\"spawn_outside_ctx\":{PF.SpawnOutside}");
                    if (!anomOwner && PF.OwnerMismatch > 50 && PF.OwnerMismatch > PF.ParkCreated && (anomOwner = true)) PTrace.E("anomaly", $"\"kind\":\"owner_mismatch_high\",\"owner_mismatch\":{PF.OwnerMismatch},\"parked_in_ctx\":{PF.ParkCreated}");
                }
            }
            // Ctrl+Shift+P：显示/隐藏面板（原版和本机其他自制模组都没用这个组合；输入框有焦点时不响应）
            if (UIView.activeComponent is UITextField) return;
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl), shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (ctrl && shift && Input.GetKeyDown(KeyCode.P)) PPanel.Toggle();
        }
    }
}
