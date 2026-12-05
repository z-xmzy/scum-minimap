# 地堡地图生成管线（bunker-rooms 修复版）

地堡资产（`app/assets/bunkers`：atlas.bin、views.bin、*.tsv、PNG）不进 git。本目录是生成它们的脚本，
从 `D:\codex\SCUM-MiniMap-v2.3.25` 的各阶段目录拷来并修复。目录名保持原样，脚本靠相对的兄弟目录互相找数据。

## 2026-11-23 修复

1. **镜像模型地板丢失**：游戏里 scale 行列式为负（镜像摆放）的模型，三角形绕序会反转，原管线把地板当成天花板、
   天花板当成地板，地面被净空过滤掉。新增 `floorplans.transform_triangles()`，镜像时翻转面序；atlas、显示层、
   房间填色全部改用它（`bunker-20261102/supplement_geometry.py` 原本就处理了镜像，未改）。
   效果：普通地堡 17 间小实验室/防化室（A_2、B_0、B_4、C_1、D_0、D_3、Z_0、Z_2）补全；
   四座废弃地堡电梯底部通道从约 10% 补到 93–100%。单元测试 `test_geometry.py`。
2. **房间识别**（`decorate_views.py`）：G 区实验室 `BP_Room_G_Lab_*`、`WareHouse`、`BP_SM_Room_*`；
   空军基地等补充场景的房间模型按 mesh-manifest 找回；按家具识别卫生间/办公室/军械室/宿舍/储藏室；
   没有房间外壳模型的安检室、维修间只在原点附近标名字，不填色。
3. **游戏更新核对**：`Dump-Scenes.ps1` 只读导出当前游戏的地堡场景，`scene_diff.py` 和旧数据对比。
   build 26789993 与 26320533 相比地堡房间和结构没有变化（只有电线随机变体、二战地堡外沙袋/阻挡体）。

## 2026-12-06 修改（v2.8.3）

1. **夹层归属**（`build_views.py` 的 `detached_pieces`）：一个高度层原来整块分给一个楼层。现在把它拆成连通的小块，
   某块（小于该层一半、至少 4 m²）只和另一楼层接触（接触格 ≥20 且 ≥ 本层 3 倍）就挪过去。例：C1 两个正门入口从地下2层
   归到地下3层；B0、B4、Z0、Z2 也有块挪层。研究所、海军基地、空军基地不做（软件里按一层显示）。
2. **医疗室**（`decorate_views.py`）：有 `Hospital_Bed` 就是医疗室（原来要求同时有 EKG，带病床的 BP_Room_C_03 被判成办公室）。
3. **针柜**：`BPLockpick_Medical_Container`（直接摆放或子 Actor）在所在楼层写一行 `labels-bounded.tsv`，kind=`medcab`。
4. 旧证据标签「武器柜」不再写出。
5. 软件端规则（不在管线里）：秘密地堡不加载；research/naval/airbase 只当一层；没房间且面积 < 最大层 1/4 的视图算楼梯间；
   坡道按高度上色。

重跑：`build_views.py → decorate_views.py → build_entrances.py → build_connections.py`（约 10 分钟），
先把 `app/assets/bunkers` 和 `checks/room-walls` 挪走。2.8.3 的资产相对 2.8.2 变了 bunkers 里的若干 PNG、views.bin 和 tsv。

## 重建顺序

工作目录按以下布局放（输入数据从 D:\codex 拷贝，不改原件）：

```
<W>/bunker-extraction-20261031/   本目录同名脚本 + output/ + calibration/（原提取数据）
<W>/bunker-20261101/              Build-BunkerAtlas.py → Add-StairSurfaces.py
<W>/bunker-20261102/              + extracted/（原补充数据）；Build-BunkerAtlas.py → Add-StairSurfaces.py → Merge-Atlas.py
<W>/marker-icons-20261103/app/assets/bunkers/   ← 拷入 bunker-20261102/assets/bunkers/*
<W>/bunker-complete-20261104/     + research/；tools/build_views.py → decorate_views.py → build_entrances.py → build_connections.py
```

注意：`decorate_views.py` 只能在 `build_views.py` 之后跑一次（`build_entrances.py` 会改图尺寸），重跑要先删
`checks/room-walls` 和 `app/assets/bunkers` 从 build_views 开始。设 `PYTHONDONTWRITEBYTECODE=1`。

最终资产 = `marker-icons-20261103/app/assets/bunkers/*`（检测层）+ `bunker-complete-20261104/app/assets/bunkers/*`（显示层）。
验证：`source/tests/Test-BunkerMaps.ps1`、`Test-BunkerLayout.ps1`、`Test-BunkerRendering.ps1`（路径用纯英文目录，中文路径会让测试程序拿不到参数）。
