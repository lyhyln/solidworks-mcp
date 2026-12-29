# SOLIDWORKS MCP

通过自然语言控制 Windows 上的 SOLIDWORKS 2024。这个本地 MCP 服务用 C# 编写，通过标准输入输出与 Codex 等客户端通信，通过 COM 接口在桌面版 SOLIDWORKS 中创建可编辑的零件、定位装配体和工程图。

> 画一个外径 100 mm、厚 10 mm、中心通孔 Ø30 的端盖。在 Ø70 的分布圆上均布四个 Ø10 通孔，从正 X 方向起排。保存原生零件，导出 STEP 和等轴测预览。

<img src="endcap.png" width="560" alt="SOLIDWORKS 生成的四孔端盖等轴测视图">

[建模参数](endcap.json) · [STEP 实体](endcap.step) · [A3 第一角法视图底稿](endcap-a3.pdf) · [全部工具参数](tools.json)

## 快速开始

需要 Windows x64、本机可正常运行的 SOLIDWORKS 2024、随软件安装的 `api\redist` 接口库和 .NET Framework 4.x 的 64 位 C# 编译器。已在中文版 32.0.1 上测试。仓库不包含 SOLIDWORKS 程序、许可或厂商 DLL。

### 1. 编译并自检

在仓库根目录打开 PowerShell 7，依次运行以下命令。构建和自检已在 PowerShell 7.7 验证。若系统限制本地脚本运行，请在获准执行脚本的环境中构建。

```powershell
.\Build.ps1
.\Test-Mcp.ps1
```

编译产物为 `bin\sw-local.exe`。自检会启动服务，核对握手、14 个工具、中文编码、参数校验和响应状态。自检不会启动 SOLIDWORKS 或生成模型。

如果自动定位失败，可给 `Build.ps1` 传入 `-SolidWorksDir`，指向包含 `SLDWORKS.exe` 的安装目录。重复构建请指定新的 `-OutputDirectory`，并将新程序的完整路径传给 `Test-Mcp.ps1 -Executable`。

### 2. 在 Codex 中注册

已安装 Codex CLI 时，先用 `codex mcp list` 检查是否已注册同名服务。首次安装可使用以下命令。

```powershell
$workspace = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'SOLIDWORKS-MCP'
New-Item -ItemType Directory -Force -Path $workspace | Out-Null
$server = (Resolve-Path -LiteralPath '.\bin\sw-local.exe').Path
codex mcp add solidworks --env "SW_MCP_WORKSPACE=$workspace" -- "$server"
codex mcp get solidworks
```

新开一个 Codex 对话，发送“用 solidworks 检查连接、版本和模板，尚未启动时调用 sw_start”。若需移除注册，运行 `codex mcp remove solidworks`。其他支持 stdio 的 MCP 客户端可将启动命令设为该程序的绝对路径，并传入同名工作目录环境变量。

### 3. 生成并检查第一件零件

1. 用 `sw_status` 确认只有一个运行中的 SOLIDWORKS 2024 实例。程序使用系统公共应用数据目录下 `SOLIDWORKS\SOLIDWORKS 2024\templates` 中的 `gb_part.prtdot`、`gb_assembly.asmdot` 和 `gb_a3.drwdot`。
2. 将 [endcap.json](endcap.json) 的内容作为 `sw_make_flange` 的参数，或直接发送页首示例。文件名必须在工作目录中可用。想先检查输入，可添加 `"dry_run": true`。
3. 用 `sw_inspect` 读取实体、特征树和尺寸。示例应有 1 个实体、3 张完全定义草图、1 个拉伸、2 个切除和 1 个圆周阵列。
4. 要把四孔一起扩大，使用 `sw_edit_copy`。从 `sw_status` 取得真实的活动文档路径作为 `target`，选择新文件名，将 `孔径@安装通孔截面` 从 10 改到 12 mm。默认只预检，传入 `dry_run=false` 才会在副本上执行。完成后再次检查孔径和孔心。

| 实测端盖 | 安装通孔 | 厚度 | 实体体积 |
| --- | --- | --- | --- |
| 初始件 | 4 × Ø10 | 10 mm | 68 329.640 mm³ |
| 改参副本 | 4 × Ø12 | 10 mm | 66 947.339 mm³ |

两件的安装孔心均为 (35, 0)、(0, 35)、(−35, 0)、(0, −35) mm。两件原生模型都在 SOLIDWORKS 中只读重开过。改参前后的原件校验值一致。

## 工具一览

| 任务 | MCP 工具 | 说明 |
| --- | --- | --- |
| 连接与查看 | `sw_status` · `sw_start` · `sw_open` · `sw_view` · `sw_inspect` | 检查实例、启动、打开文档、切换视角、读取尺寸和特征 |
| 参数化建模 | `sw_make_flange` · `sw_make_plate` · `sw_make_shaft` | 圆盘、法兰、四孔安装板、实心和空心阶梯轴，含体积校验 |
| 自定义零件 | `sw_build_part` · `sw_edit_copy` | 圆、矩形、多边形草图，拉伸、切除、圆角、倒角，副本改参 |
| 装配 | `sw_make_assembly` · `sw_check_interference` | 按坐标与角度放置组件，检查不同组件间的实体重叠体积 |
| 工程图与导出 | `sw_make_drawing` · `sw_export` | A3 三视图与等轴测视图。按文档类型导出 STEP、PNG、STL、Parasolid 或 PDF |

## 使用边界

- 新文件只写入指定工作目录，已有同名文件会被拒绝。读取外部文档时，请先在 SOLIDWORKS 中打开，核对活动文档路径。服务不监听网络端口，客户端可能将读取到的路径、特征名和尺寸送入对话。
- 改参要求已保存、无未保存改动且完成重建的单配置独立零件。仅支持可写的线性驱动尺寸。多边形草图可能需要补充约束。生成过程中请避免切换文档。
- 定位装配默认固定各组件，不自动求解配合。干涉检查按当前配置计算，单纯接触不计入结果，不覆盖运动范围或制造公差。
- **工程图为视图底稿。** 正式使用前需复核投影并补全必要的剖视、尺寸、公差、材料和标题栏。示例参数仅用于演示。
- 遇到中断或保存错误，先用 `sw_status` 核对活动文档与磁盘上的文件。可能已经生成了部分特征或副本，请勿直接重复写入。
