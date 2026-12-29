# 从源码构建

在 Windows x64 安装 PowerShell 7、uv 和 .NET Framework 4.8。编译脚本使用系统自带的 Framework64 C# 编译器。第一次执行时 uv 会创建 Python 3.13 虚拟环境，缺少解释器时可能联网。Python 工具只用标准库。

## 1. 准备樱空汉化输入

请使用自己获准使用的材料。在项目根目录建立下列目录，两个 EXE 仅作为数据读取，无需运行。

| 本机路径 | 原包文件 | 字节数 |
| --- | --- | ---: |
| `inputs/2/sakura.exe` | EP2+ 修正补丁中的 `9-nine-天色天歌天籁音.exe` | 42,024,448 |
| `inputs/3/sakura.exe` | Ver1.1 中的 `nine_haruiro_CHS.exe` | 45,768,192 |
| `inputs/4/update.pck` | V1.1 中的 `update.pck` | 3,197,380 |

程序核对三份输入的 SHA-256 和每部剧本清单。可以使用项目外的私有目录，以下两次调用都传入同一个 `-Inputs` 参数。

## 2. 在本机取得对照数据

这一步只在自己构建安装器时需要。安装现成的差分包时，程序会自动执行相应的本地读取。

```powershell
./Build.ps1 -Mode Export
```

在项目根目录生成 `export/2/video/`、`export/3/video/` 和 `export/4/video/`。对每一部按以下步骤操作。

1. 退出游戏。若游戏安装目录已有 `video/` 文件夹，请先查明来源，不能合并或覆盖。不要改名或替换 `video.xp3`。
2. 将对应的整个 `video/` 复制到游戏 EXE 所在目录，包括空的 `original/`。通过 Steam 启动，等游戏在标题阶段读完原文件并自动退出。会产生游玩记录，可能出现云同步提示。遇到存档冲突请取消。
3. 查看 `video/original/s9-complete.log` 的最后一行。第二、三、四部分别应为 `ok 39`、`ok 51`、`ok 55`。若没有完成记录，先移走本次临时脚本，再检查游戏版本和目录权限。
4. 把本次新建的 `original/` 移至 `inputs/部数/original/`。核对并撤下本次的 `video/envscript.tjs` 和空目录。请勿保留导出入口，也不要把任何本地游戏文件提交到 Git。

每部 `original/` 应包含 36、48 或 52 个 `*.txt.scn`，以及 `syslangtext_cn.ini`、`help_conf_cn.txt`、`help_exch_cn.txt`。只接受本机游戏提供的原始三栏数据。

## 3. 打包与测试

```powershell
./Build.ps1
./installer/TestRealPayload.ps1 -InstallerPath ./build/9-nine_Sakura_Steam_EP2-4.exe -OriginalDirectory ./inputs
```

三合一成品位于 `build/9-nine_Sakura_Steam_EP2-4.exe`。隔离测试要求 EXE 位于项目内，`-OriginalDirectory` 指向项目目录或其父目录下的输入子目录。构建本身允许其他路径。测试只使用模拟游戏目录和本地原始输入，不启动 Steam。构建脚本拒绝覆盖已有输出，可通过 `-Out` 指定新目录。完成后妥善清理本次生成的原文副本。

只有一部游戏时，可以跳过三合一编译，单独生成该部的差分 ZIP。把下方的 `2` 换成目标部数。先按第 2 步准备对应输入。生成的 ZIP 供构建和验证使用，不能直接解压进游戏。

```powershell
uv venv --python 3.13 .venv
uv run --no-project --python ./.venv/Scripts/python.exe python -B tools/prepare_export.py --inputs inputs --out export-one --parts 2
# 按第 2 步操作，在 inputs/2/original 中准备本机文件
uv run --no-project --python ./.venv/Scripts/python.exe python -B script/build.py --inputs inputs --out build-one --parts 2
```
