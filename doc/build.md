# 从源码构建一键安装器

**自行构建需要自备樱空简中译文和对应版本的正版 Steam 游戏。** 使用 [Release 一键安装器](https://github.com/SnowAmberX/9nine_EP2-4_Retranslation_Patch/releases/latest) 可跳过本文。

以下路径都以包含 `Build.ps1` 的项目根目录为起点。三合一 EXE 需要三部材料。请在 Windows x64 上准备 PowerShell 7、uv、.NET Framework 4.8，并在项目根目录打开 PowerShell。首次运行时，uv 会创建 Python 3.13 虚拟环境，可能需要联网获取解释器。

## 1. 确认自己手上的译文格式

### A. 已有按 Steam 场景对齐的 JSON

手动建立下面的三个目录，把每部的 JSON **直接放进对应的数字目录**。不要多套一层 `scripts` 或 `chs_text`。目录树只列出每部的一个剧本示例。

```text
项目根目录/
├─ Build.ps1
├─ resource/
│  └─ chs_text/
│     ├─ 2/
│     │  └─ b01.txt.json       ← 第二部共 36 份剧本
│     ├─ 3/
│     │  └─ c01a.txt.json      ← 第三部共 48 份剧本
│     └─ 4/
│        ├─ d01.txt.json       ← 第四部共 52 份剧本
│        └─ chartlist.json     ← 第四部另需 1 份流程图
└─ inputs/
   ├─ 2/original/              ← 第二步生成的本机游戏文件
   ├─ 3/original/
   └─ 4/original/
```

三个目录应分别有 **36、48、53** 个 JSON 文件。每个 `*.txt.scn` 对应同名的 `*.txt.json`，例如 `b01.txt.scn` 对应 `b01.txt.json`。请保留文件名和条目顺序，目录里不要放说明文件、备份或子目录。参见[字段与格式示例](../resource/README.md)。

简中路径固定为 `resource/chs_text/`。`-Inputs` 只改变原包与本机游戏输入的根目录。已有合规 JSON 的用户执行第 2 步后直接跳到第 4 步。

### B. 只有樱空汉化原包

先在本机解压你获准使用的原包，按下表复制并重命名文件。**此时不要创建 `resource/chs_text/`**，第 3 步会自动生成。无需运行其中的 EXE，也不要把它们复制到 Steam 游戏目录。

| 部数 | 从原包取出的文件 | 在本项目中放到 | 已验证字节数 |
| --- | --- | --- | ---: |
| 第二部 | EP2+ 修正补丁的 `9-nine-天色天歌天籁音.exe` | `inputs/2/sakura.exe` | 42,024,448 |
| 第三部 | Ver1.1 的 `nine_haruiro_CHS.exe` | `inputs/3/sakura.exe` | 45,768,192 |
| 第四部 | V1.1 的 `update.pck` | `inputs/4/update.pck` | 3,197,380 |

工具会核对原包的 SHA-256。RAR、ZIP、普通文本或改了扩展名的原包不能直接当作 JSON 使用。

## 2. 在本机准备 Steam 游戏输入

两种方式都要执行这一步。如果已经准备好完整的三部 `inputs/数字/original/`，可以跳过。先退出游戏，确认 Steam 云同步正常。

```powershell
./Build.ps1 -Mode Export
```

脚本优先从各部的本地 JSON 文件名确定剧本清单。某部的 JSON 目录不存在时，会读取上表对应的原包。随后在项目根目录生成 `export/2/video/`、`export/3/video/`、`export/4/video/`。每部依次操作如下。

1. 找到 Steam 游戏的 EXE 所在目录。如果已有 `video/` 文件夹，先核对来源并用旧安装器恢复，切勿覆盖或合并文件夹。不要动 `video.xp3`。
2. 以第二部为例，把整个 `export/2/video/` 复制到游戏目录，包括里面空的 `original/`。通过 Steam 启动游戏，等待标题阶段读取完毕并自动退出。Steam 可能记录游玩时间，遇到存档冲突请取消。
3. 打开游戏目录中的 `video/original/s9-complete.log`。最后一行应为第二部 `ok 39`、第三部 `ok 51`、第四部 `ok 55`。缺少完成记录时，请先移走本次临时脚本，再检查版本或目录权限。
4. 把本次生成的整个 `video/original/` 文件夹移到项目根目录下的 `inputs/2/`，使示例文件位于 `inputs/2/original/b01.txt.scn`。第三、四部分别放在 `inputs/3/original/`、`inputs/4/original/`。核对后撤下本次创建的 `video/envscript.tjs` 和空目录。

每部的 `original/` 里应有 36、48 或 52 份 `*.txt.scn`，另有 `syslangtext_cn.ini`、`help_conf_cn.txt` 和 `help_exch_cn.txt` 三份界面文件。

## 3. 仅原包用户需要在本机生成 JSON

在项目根目录运行以下命令。第 2 步已创建虚拟环境时，第一行会自动跳过。

```powershell
if (-not (Test-Path -LiteralPath ./.venv/Scripts/python.exe)) { uv venv --python 3.13 .venv }
uv run --no-project --python ./.venv/Scripts/python.exe python -B tools/import_sakura.py --inputs inputs --out resource/chs_text
```

导入器会按 Steam 的场景、语音标识和分支对齐译文，生成第 1 步所列的固定目录。它拒绝覆盖已有目录。如果要保留已有的校对结果，可以改用 `--out build/compare`，核对后只把所需的数字目录放到 `resource/chs_text/` 下。

## 4. 构建并验证

```powershell
./Build.ps1
./installer/TestRealPayload.ps1 -InstallerPath ./build/9-nine_Sakura_Steam_EP2-4.exe -OriginalDirectory ./inputs
```

生成的三合一安装器是 `build/9-nine_Sakura_Steam_EP2-4.exe`。隔离测试不启动 Steam，要求 EXE 位于项目内，`-OriginalDirectory` 指向项目目录或其父目录下的输入子目录。

构建脚本拒绝覆盖已有输出。如果 `build/` 已存在，可用 `./Build.ps1 -Out build/next` 指定新目录，测试时相应调整 EXE 路径。若移动了 `inputs/`，导出与构建都要传入相同的 `-Inputs`，导入脚本也要相应调整 `--inputs`。

## 只构建单部差分包

以第二部为例。只需准备这一部的材料。单部 ZIP 仅供验证，不能直接解压进游戏。已有虚拟环境时跳过第一行。

```powershell
uv venv --python 3.13 .venv
uv run --no-project --python ./.venv/Scripts/python.exe python -B tools/prepare_export.py --inputs inputs --out export-one --parts 2
# 按第 2 步操作，使用 export-one/2/video/，准备 inputs/2/original/
# 已有第二部 JSON 时跳过下一行
uv run --no-project --python ./.venv/Scripts/python.exe python -B tools/import_sakura.py --inputs inputs --out resource/chs_text --parts 2
uv run --no-project --python ./.venv/Scripts/python.exe python -B script/build.py --inputs inputs --out build/one --parts 2
```

译文、原包和游戏导出文件均留在本机。请勿把这些文件或安装后生成的四语剧本上传到仓库、Issue 或构建日志。
