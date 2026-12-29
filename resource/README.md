# 本地简中数据格式

自行构建时，把自备译文放到项目根目录下的 `resource/chs_text/2/`、`resource/chs_text/3/`、`resource/chs_text/4/`。这些目录仅供本地使用。只有 EXE 或 PCK 原包时，请按[构建指南](../doc/build.md)生成 JSON。

| 目录 | 文件示例 | 剧本数 | 对白 | 文字选项 |
| --- | --- | ---: | ---: | ---: |
| `resource/chs_text/2/` | `b01.txt.json` | 36 | 11,371 | 7 |
| `resource/chs_text/3/` | `c01a.txt.json` | 48 | 11,935 | 13 |
| `resource/chs_text/4/` | `d01.txt.json` | 52 | 14,538 | 27 |

每个剧本使用 UTF-8 编码，顶层包含 `dialogues` 和 `options` 两个数组。以下是虚构的格式示例。

```json
{
  "dialogues": [
    {"scene": 0, "row": 0, "speaker": null, "text": "这里是旁白。"},
    {"scene": 0, "row": 1, "speaker": "示例角色", "text": "今天想去哪儿？"}
  ],
  "options": [
    {"scene": 0, "row": 0, "text": "去图书馆"}
  ]
}
```

- `scene` 和 `row` 从零计数，分别对应场景序号和该场景内的原始行号。对白和选项分别计数。保持原有顺序和排版控制符。
- 旁白的 `speaker` 使用 `null`。没有选项时保留 `"options": []`。
- 第四部还需要 `resource/chs_text/4/chartlist.json`，内容为 82 组流程图文字。每组为字符串数组，首行包含分组标记，其余各行保留原缩进。
- 需要从自备原包生成文件时，使用 `tools/import_sakura.py` 即可，无需手动整理数万行记录。
