# Parking Fee / 停车收费

- [English](#english) — 1. Features · 2. Install · 3. Limits · 4. Next
- [中文](#中文) — 一、功能 · 二、安装 · 三、局限 · 四、下一步

> Cities: Skylines 1.21.2-f5 (offline / non-Steam build). 城市天际线 1.21.2-f5（离线版）. Self-made, personal use. 自制，个人使用。

## English

**Parking Fee 0.1.3** — Private cars pay per parking event and the money goes to the city: parking lots charge every time, roadside parking only charges a small fee with a probability. Park Life parking lots stop acting as tourist attractions (visitor places set to 0, entertainment kept). When parking gets expensive, some citizens leave the car at home or park somewhere cheaper nearby; low-income citizens react more.

### 1. Features

- Charged where the parked car is actually created (VehicleManager.CreateParkedVehicle) inside PassengerCarAI.ParkVehicle, so it also works with TM:PE's Advanced Parking AI; spawning a car at home or swapping to an electric car is never charged. Service vehicles and trucks never pay.
- Prices per visit: roadside ₡1 with 30% chance, small / large / multi-storey lot ₡3 / ₡4 / ₡5, other parking assets ₡3, parking spaces of shops/offices are left alone (always free; drivers heading to such buildings are never nudged, 0.1.3), own home always free. Income shows up in the Economy panel under Road Tolls (same class as toll booths).
- Park Life parking lots (and other ParkBuildingAI assets named 'parking') get visitor places 0; entertainment and land value effect stay; restored when the option or the mod is turned off. Road-access requirement kept as before.
- Drive less: before a trip the citizen estimates the parking fee around the destination (recent parking mix × current prices) and may walk / take transit instead. Park farther: lots more expensive than the roadside alternative may be skipped; if nothing cheaper is nearby the driver parks there anyway. Both scale with wealth (low 2×, mid 1×, high 0.4×) and are capped.
- Panel (Ctrl+Shift+P): today / last 7 days income, roadside vs lot counts, reactions, lot status, TM:PE status; floating +₡ texts; event feed with jump. JSONL trace log ParkingFeeTrace\trace_*.jsonl (session start with patch result, recognised lots and original visitor places, TM:PE and Parking AI state, sampled fees and reactions, heartbeat).

### 2. Install

Building on section 1, installing is a file copy. Tested on 1.21.2-f5 only.

1. Copy the release folder `ParkingFee` (dll + CitiesHarmony.API.dll if present) to `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`.
2. Requires the Harmony mod (CitiesHarmony) unless the mod is read-only.
3. Enable it in Content Manager → Mods. All settings are in Options → Mod Settings and apply immediately.

### 3. Limits

- 0.1.0 is compiled and self-checked only, not tested in game yet.
- Roadside vs building is decided by whether the parked position lies inside a building footprint that has car parking spaces.
- Park farther only re-orders the game's own nearby search (vanilla looks 16 m around the destination for building spaces); it does not plan a walk from a distant cheap lot. Under TM:PE's Parking AI it only acts when the trip starts.

### 4. Next

Report issues with the game's `output_log.txt`; the mod logs with its own prefix.

---

## 中文

**停车收费 0.1.3**：私家车每停一次车按次收费，钱进城市收入：停车场每次必收，路边按几率收很便宜的一笔。园林大道停车场不再当景点（游客位改 0，娱乐值保留）。停车贵了，有人这趟不开车、或者去附近便宜的车位；低收入的人更敏感。

### 一、功能

- 在 PassengerCarAI.ParkVehicle 里、车真正停下（VehicleManager.CreateParkedVehicle）时收费，所以 TM:PE 开着高级停车 AI 也有效；出门前在家门口「变一辆车」、换电车都不收。服务车、货车不收。
- 每次价格：路边 ₡1、30% 几率收；小型 / 大型 / 多层停车场 ₡3 / ₡4 / ₡5；其他停车场资产 ₡3；商店、单位等楼里自带的车位不管（永远免费；去这种楼的司机也不劝少开车、不让停远、不飘字，0.1.3）；自家车位永远免费。收入在经济面板「道路收费」一栏（和收费站同一类）。
- 园林大道停车场（以及名字带 parking 的其他 ParkBuildingAI 资产）游客位改 0；娱乐值和地价效果保留；关开关或禁用模组就恢复。连路要求和改之前一样。
- 少开车：出门前按目的地一带的预期停车费（最近的停车位置分布 × 当前价格），有一定几率这趟改走路/坐公交。停远一点：比路边贵的停车场有一定几率跳过；附近没有更便宜的就照停。两种都按富裕档（低 2 倍、中 1 倍、高 0.4 倍）并设上限。
- 面板（Ctrl+Shift+P）：今日/近 7 天收入、路边和停车场次数、嫌贵的反应、停车场改属性状态、TM:PE 状态；收费飘字；事件播报可跳转。JSONL 追踪日志 ParkingFeeTrace\trace_*.jsonl（开局写补丁结果、识别到的停车场和原游客位、TM:PE 与高级停车 AI 状态，抽样记收费和反应，定时心跳）。

### 二、安装

承接上一节，安装就是拷文件。只在 1.21.2-f5 上测过。

1. 把发布包里的 `ParkingFee` 文件夹（dll，以及附带的 CitiesHarmony.API.dll）拷到 `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\`。
2. 需要先装 Harmony（CitiesHarmony），只读类 mod 除外。
3. 在「内容管理器 → 模组」里勾选。设置都在「选项 → 模组设置」，改了立即生效。

### 三、局限

- 0.1.0 只编译和自检过，还没进游戏实测。
- 路边还是楼里，按停车点是否落在「带汽车车位的建筑」占地里判断。
- 「停远一点」只是让游戏自己的就近搜索跳过贵的（原版只在目的地 16 米内找楼里车位），不会专门规划从远处便宜停车场走过去；TM:PE 高级停车 AI 下只在出发订车位时起作用。

### 四、下一步

遇到问题附上游戏的 `output_log.txt`，本 mod 的日志都带自己的前缀。
