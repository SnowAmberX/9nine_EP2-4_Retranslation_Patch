# 9-nine- 第二至四部 · Steam 四语补丁

## 鸣谢樱空汉化组

**感谢樱空汉化组为第二、三、四部制作的简体中文汉化。** 本项目由玩家独立维护，负责 Windows 上的 Steam 版适配。汉化成果归樱空汉化组所有。

[樱空汉化组论坛首页 · KDays](https://bbs2.kdays.net/thread/90)

**[下载 Windows 一键安装器](https://github.com/SnowAmberX/9nine_EP2-4_Retranslation_Patch/releases/download/v1.1.0/9-nine_Sakura_Steam_EP2-4_v1.1.0.exe)** · [发布说明与校验值](https://github.com/SnowAmberX/9nine_EP2-4_Retranslation_Patch/releases/tag/v1.1.0) · [自行构建](doc/build.md)

在日文、英文和官方繁体中文之外，增加独立的简体中文正文选项。三部共用一个安装器，可以只勾选自己拥有的游戏，安装和恢复都用同一个 EXE。点击安装器顶部的论坛链接可访问汉化组专版。

安装时，程序从本机游戏读取日文、英文、繁体中文和系统界面，在本机生成四语剧本。安装器不上传游戏数据，不替换 XP3、EXE 或 DLL，也不捆绑字库。

| Steam 版 | 已测试 Build ID | 剧本文件 | 对白 | 文字选项 |
| --- | ---: | ---: | ---: | ---: |
| [第二部 · 天色天歌天籁音](https://store.steampowered.com/app/1033420/) | 4060168 | 36 | 11,371 | 7 |
| [第三部 · 春色春恋春熙风](https://store.steampowered.com/app/1142830/) | 5514870 | 48 | 11,935 | 13 |
| [第四部 · 雪色雪花雪之痕](https://store.steampowered.com/app/1424660/) | 6412439 | 52 | 14,538 | 27 |

## 安装与切换

1. 先退出游戏，打开 Steam，确认云同步正常。若装过旧版，请先用原来的安装器恢复原版。
2. 打开下载的 `9-nine_Sakura_Steam_EP2-4_v1.1.0.exe`，勾选需要的部数，点击 **安装所选**。不需要把 EXE 放到游戏目录。
3. 安装器逐部通过 Steam 启动到标题阶段，读取本机文件后自动退出、合并并校验。请等待安装器报告完成。Steam 可能记录游玩时间或显示云同步提示。若有存档冲突，请先取消启动并处理冲突。
4. 重新启动游戏，进入 **Config → System → Main Text Language**。从繁中向右切换一项即可选简中。窗口顶部的语言菜单可能仍只有三种语言。

**简中范围**为正文、姓名、文字选项和第四部流程图。系统菜单、帮助和图片使用游戏自带资源，部分仍是繁中或其他原文。本版使用 Windows 的微软雅黑 UI，系统缺少简中字体时可能缺字。《新章》未包含在内。

## 恢复与更新

先把主语言、界面语言和副字幕切回游戏原有选项，再退出游戏。用**同一份安装器**选择已安装的部数，点击 **恢复原版**。游戏更新后仍可核验并恢复未改动的补丁。

游戏目录仅新增 `video/`，与原文件 `video.xp3` 分开。遇到已有目录、文件被改动、未知游戏版本或校验失败时，按提示核对，保留自己的文件。请勿直接删除不明目录。异常中断时参考[临时文件恢复说明](doc/verification.md#发布物和本机文件)。

## 自行构建

**自行构建需要自备樱空汉化材料和正版 Steam 游戏。** 简中 JSON 固定放在 `resource/chs_text/2/`、`resource/chs_text/3/`、`resource/chs_text/4/`。如果手里是樱空原包，先按[构建指南](doc/build.md)把两个 EXE 和一个 PCK 放入 `inputs/` 对应子目录，再在本机转换。使用 Release 安装器的玩家无需执行构建步骤。

[实现和测试说明](doc/verification.md)记录了脚本对应关系、分支差异和验证范围。

## 参考与使用范围

感谢 [Madao-1639 的第一部项目](https://github.com/Madao-1639/9nine_EP1_Retranslation_Patch)提供四语注册思路。早期适配参考过 f3ngka0 的[第二部](https://github.com/f3ngka0/9-nine-ep2-sc-patch)、[第三部](https://github.com/f3ngka0/9-nine-ep3-sc-patch)和[第四部](https://github.com/f3ngka0/9-nine-ep4-sc-patch)项目。本版直接使用本机游戏，不包含这些项目的剧本和界面素材。

本项目允许下载、自行编译和本地使用自编工具。原作与汉化成果的权利分别归各自作者。请遵守原作者的使用条件，不要把本机导出内容、合并后的剧本、原包或存档提交到仓库、Issue 或构建日志。
