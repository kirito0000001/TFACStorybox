# UpdateKit — 工具箱热更新组件

四个 WinUI 工具箱（AX 管理器 / 零境素材 / 剧情填表 / 幻杀卡牌）共用的一份更新实现。
血统取自**剧情工具箱**（`GalExcleTools`）那一套 —— 它是四份实现里最完整的一代。

> 这一份是**真源**。各仓库里的 `UpdateKit\` 是它的副本，由同步脚本复制，不许手改。

## 形态：共享源码，不是类库

组件是**一堆源码文件**，被复制到各工具箱仓库根目录（与工具工程同级），随宿主的默认通配一起编译。
刻意不做成独立类库工程，原因很实际：

- WinUI 类库会把面板编成独立的 `.xbf`，出包时 `Copy-WinUiCompiledResources` 会不会带上它没有把握 ——
  这类问题只在"出包后才启动崩"的时候暴露，代价太大；
- 跨程序集就得把一批 `internal` 全改成 `public`，改动面大且没有编译器帮忙验证；
- 四个仓库的 WindowsAppSDK 版本不同（2.0.1 / 2.3.1），类库还要处理版本统一。

共享源码全部避开：放进项目目录就参与编译，`.xbf` 与今天完全同一条路径，`internal` 一个都不用改。

## 为什么是「每个项目自带一份」

各工具箱仓库单独 clone 下来就能编译，用户那边也不用多装任何东西。代价是**改组件要同步**，
所以同步这件事必须可验证：

```powershell
# 看各仓库副本和真源差在哪（只读）
.\Scripts\UpdateKit\Sync-UpdateKit.ps1 -Verify

# 把真源复制到各仓库（会写 updatekit-manifest.json）
.\Scripts\UpdateKit\Sync-UpdateKit.ps1 -Apply
```

每个源文件首行都有一个标记：

```csharp
// <updatekit file="Core/UpdateService.cs" kit="1.0.0" origin="AxTools\Tools\UpdateKit" />
```

副本里哪个文件少了这行、或被改过，`-Verify` 会点名报出来。手改副本 = 下次同步被覆盖，
所以发现问题一律"先改真源，再同步"。

## 一个工具接入要做的事（正好四处）

1. **profile** —— 在 `App.xaml.cs` 启动时、建主窗口之前初始化七条差异值（另有可选的 `WorkRootDirectory`，见下）：

   ```csharp
   AxTools.UpdateKit.UpdateKitProfile.Initialize(new AxTools.UpdateKit.ToolboxUpdateProfile
   {
       StableKey = "GalExcleTools",
       DisplayName = "TFAC剧情箱-轮椅版",
       EntryExe = "TFAC剧情箱-轮椅版.exe",
       GiteeOwner = "xiaojie578",
       GiteeRepository = "TFACStorybox",
       UserAgent = "GalExcleTools-Updater/1.0",
       LocalAppDataFolder = "GalExcleTools",
   });
   ```

   `WorkRootDirectory` 可选，不填仍沿用 `%LOCALAPPDATA%\{LocalAppDataFolder}`；填绝对路径后，
   `Updates` / `UpdateRunners` / `UpdateStaging` / `UpdateLogs` / 启动标记全部落到该工作根。
   工作根随用户设置切换时，重新 `Initialize` 一份新 profile 即可，默认缓存目录会实时跟随。

2. **日志出口** —— 让宿主实现 `IUpdateKitLogSink` 并 `UpdateKitLog.SetSink(...)`（通常就是包一层已有的 ToolboxLog）
3. **设置层实现接口** —— `SettingsViewModel : ObservableObject, IUpdateSettings`（八个成员，语义照旧）
4. **设置页那一行** —— 命名空间指向 `using:AxTools.UpdateKit.Controls`，并给两个依赖属性：

   ```xml
   <controls:UpdateSettingsPanel Update="{Binding Update}" Settings="{Binding Settings}" />
   ```

工程文件不用改：`UpdateKit\` 在项目目录里，`*.cs` 与 `*.xaml` 都被默认通配收进去。

除此之外不该再动组件任何一行。想给自己工具特判，说明这个差异应该变成 profile 上的一格。

## 组件必须保留的能力（接入验收项，缺一条算没接全）

| 能力 | 为什么不能省 |
| --- | --- |
| **分卷 `parts[]` 拼接** | 整包超 Gitee 单附件 100 MiB 时发布侧会切成 `part01..part99`；客户端按清单顺序字节级追加，拼完还要按整包 SHA-256 再验一次。只认 `assets[0]` 的旧写法装不了这种包。 |
| **增量 `delta`** | 带 `baseSha256` 逐项核对，对不上就整体拒绝 —— 绝不混装。 |
| **镜像白名单** | C# 与覆盖器读同一份规则，避免"客户端觉得能覆盖、脚本觉得不能"这种撕裂。 |
| **WindowsAppSDK 运行时闸门** | 没有运行时的机器升到框架依赖版本会直接起不来，所以宁可中止更新。 |
| **READY 握手** | 覆盖器预检通过先写 READY，主程序才退出。反过来一旦预检失败，用户只剩一个关掉的窗口。 |

## 目录

```
Tools\UpdateKit\
  KitInfo.cs                    版本号 + 同步标记 + 常量
  ToolboxUpdateProfile.cs       七条差异 + 进程级 profile 上下文
  UpdateKitLog.cs               日志出口（宿主接 sink）
  IUpdateSettings.cs            宿主设置层要实现的八个成员
  AtomicFileWriter.cs           原子写（带短重试）
  Core\                         更新链路本体（检查 / 下载 / 校验 / 应用 / 清理 / 版本）
  Models\                       清单与计划模型（含分卷与增量契约）
  Host\                         IUpdateHost + UpdateViewModel
  Controls\                     UpdateSettingsPanel（设置页那一块，四个工具长得一样）
  Assets\                       热更新覆盖.ps1 + update-whitelist.json（随包发出去的交付物）
```

## 版本号

组件里同时管着**工具箱自己的版本号**：

- `AppVersionService` 读 `ax-app-version.json`（exe 同级）→ 程序集 `InformationalVersion` → 程序集版本，
  逐级回退。旁挂文件优先，是因为 AX 会用同一份源码编出不同版本号的产物。
- 文件名由 `profile.VersionOverrideFileName` 决定；启动早期 profile 可能还没初始化，
  这一条走带兜底的读取（退回默认名），不会让程序起不来。
- 写入版本号属于**发布侧**，归 AX 的通用发布链（`Scripts\Release\Tools\Set-ToolboxVersion.ps1`），
  一次写全 csproj 四属性 + 旁挂文件，两处不许各写各的。

组件的 `KitInfo.KitVersion` 和工具自己的版本号是两码事：前者标记"组件第几版"，后者是产品版本。
