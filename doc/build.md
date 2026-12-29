# 从源码构建

完整安装器需要第二至四部的材料。只有部分游戏时，见文末的单部构建。所有文件都在本地处理。导出会实际启动 Steam 游戏，可能产生游玩记录和同步提示。请先确认 Steam 同步正常，遇到冲突先退出处理。

## 1. 准备环境

使用 Windows x64、[PowerShell 7](https://github.com/PowerShell/PowerShell)、[uv](https://github.com/astral-sh/uv) 和 .NET Framework 4.8。安装器使用 Windows 的 Framework64 C# 编译器。脚本会通过 uv 建立 Python 3.13 虚拟环境，首次缺少解释器时 uv 可能需要联网。Python 工具仅依赖标准库。

在解压后的项目根目录打开 PowerShell。准备下面的目录，`N` 代表 `2`、`3` 或 `4`。如需将素材保存在其他位置，在导出和构建时都传入相同的 `-Inputs` 路径。

```text
inputs/
  font/
    SourceHanSansCN-Bold.otf
    SourceHanSansCN-Medium.otf
    LICENSE.txt
  2/sakura.exe
  3/sakura.exe
  4/update.pck
  N/
    template/
      scn/                  对应部数全部 *.txt.scn
      main/
        syslangtext_cn.ini
        help_conf_cn.txt
        help_exch_cn.txt
      scenario/             仅第四部
        chartlist_cn.ks
    tc.txt                  第 3 步生成，开始时不需要
```

### 樱空输入

从自己获准使用的原包中取出下列文件，按上面的名称保存副本。两个 EXE 仅作为数据读取，**不要运行**。

| 部数 | 取用文件 | 已验证字节数 |
| --- | --- | ---: |
| 2 | EP2+ 汉化修正补丁中的 `9-nine-天色天歌天籁音.exe` | 42,024,448 |
| 3 | Ver1.1 包中的 `nine_haruiro_CHS.exe` | 45,768,192 |
| 4 | V1.1 包中的 `update.pck` | 3,197,380 |

### 社区模板和字体

从下方对应版本的仓库下载源码 ZIP。只复制 `dist/9-nine-epN-sc-patch/video/_patch/` 下的上述文件到各自的 `template/` 中。不要运行社区安装脚本，也不要把社区模板装进游戏。在 Windows 上使用 Git 获取时，要避免自动换行转换修改 UTF-16 文件。

| 模板 | 已核对的提交和目录 | 所需文件数 |
| --- | --- | ---: |
| 第二部 | [79e8ce4d](https://github.com/f3ngka0/9-nine-ep2-sc-patch/tree/79e8ce4d9b1e2fadf648c2a2f0e2d8ab4469a0b0/dist/9-nine-ep2-sc-patch/video/_patch) | 39 |
| 第三部 | [84d145b8](https://github.com/f3ngka0/9-nine-ep3-sc-patch/tree/84d145b8f6d954ff879e22382c8860d89405dcd9/dist/9-nine-ep3-sc-patch/video/_patch) | 51 |
| 第四部 | [235d3b11](https://github.com/f3ngka0/9-nine-ep4-sc-patch/tree/235d3b117754d188b7992ac87a649111ba75f989/dist/9-nine-ep4-sc-patch/video/_patch) | 56 |

字体可从自己已有的[第一部 v1.3.4 发行包](https://github.com/Madao-1639/9nine_EP1_Retranslation_Patch/releases/tag/v1.3.4)取出 `font/` 中的两款思源黑体 CN 和配套的 OFL 许可。只用这三个文件。

## 2. 在本地生成临时导出脚本

```powershell
./Build.ps1 -Mode Export
```

该命令检查剧本名称和顺序，只在项目中创建 `export/2/video`、`export/3/video`、`export/4/video`，每个目录中只有一份 `envscript.tjs`。它不启动 Steam，也不修改游戏。需要重做时可用 `-Out` 指向一个新的空路径。

## 3. 按部数取得官方繁体中文

每次只操作一部，核对游戏名和 [Build ID](../README.md)。先退出游戏，确保没有其他脚本或补丁影响原版语言。临时脚本通过游戏自身的剧本读取接口工作。

1. 在 Steam 中右键对应游戏，选「管理 → 浏览本地文件」。如果游戏目录已经有名为 `video` 的**文件夹**，停止操作并先确认它的来历。保留原来的 `video.xp3` 文件。
2. 将对应的 `export/N/video` 文件夹整体复制到游戏根目录。通过 Steam 启动这部游戏，在标题页等待，勿开始剧情或读档。
3. 成功后脚本会请求退出游戏。确认游戏退出后，将新文件夹里的 `sakura_tc_N.txt` 复制为 `inputs/N/tc.txt`，保持原编码和换行。不要混用部数。脚本使用固定文件名，在撤下脚本前再次启动可能覆盖上次导出。
4. 检查本次新建的 `video` 目录。只移除刚复制进去的 `envscript.tjs` 和刚生成的 `sakura_tc_N.txt`，目录为空后再移除。如果存在其他文件，请保留并检查。即使导出失败也要撤下临时脚本，避免下次启动自动退出。

第二、三、四部正常的文件尾行分别为 `end|11371|7`、`end|11935|13`、`end|14538|27`。如果标题显示 `check` 或未生成结果，先确认版本、模板和游戏目录中的其他补丁。不要手改计数或补空行。

## 4. 编译并验证

```powershell
./Build.ps1
./installer/TestRealPayload.ps1 -InstallerPath ./build/9-nine_Sakura_Steam_EP2-4.exe
```

第一条命令生成 `build/packs/2.zip`、`3.zip`、`4.zip` 和包含它们的 `build/9-nine_Sakura_Steam_EP2-4.exe`。第二条在隔离目录内用模拟的 Steam 安装记录测试新装、重开识别与恢复，不操作真实游戏。只对自己构建的 EXE 执行。隔离测试只接受仓库目录内的 EXE。若 `build` 已存在，指定仓库内的新目录，如 `./Build.ps1 -Out build-v2`，再相应调整测试路径。

游戏安装方法见 [README](../README.md#安装与切换)。保留个人安装器，以后恢复时需要同一份资源。完成后可以移除自己生成的本地导出副本和中间文件。不要将带台词的文件推送到公开仓库。

## 单部构建

只准备所选游戏的材料和公共字体。以下以第二部为例。生成导出脚本后，按第 3 步取得本作的 `tc.txt`，再运行最后一行。

```powershell
uv venv --python 3.13 .venv
uv run --no-project --python ./.venv/Scripts/python.exe python -B tools/prepare_export.py --parts 2
# 在游戏中完成第 3 步，并撤下导出脚本。
uv run --no-project --python ./.venv/Scripts/python.exe python -B script/build.py --inputs inputs --out build --parts 2
```

已有可用的 `.venv` 时跳过第一行。单部 ZIP 是手动安装包。退出游戏，在游戏根目录确认没有 `video` 文件夹后，新建该目录并将 `build/packs/2.zip` 解压进去，形成 `video/envscript.tjs` 和 `video/_patch/`。手动安装不生成安装器的管理标记。恢复时请先把语言切回原版，退出后仅移除自己解压的文件。
