# 应用内知识库

扩展可随包分发离线 Markdown 帮助文档，Noqaro 会在启动时自动将其挂载到应用内知识库中。

## 目录约定

在项目根目录的 `Knowledge/` 下按语言与静态资源组织：

```text
Knowledge/
├── assets/
│   └── workflow.svg
├── zh-Hans/
│   └── index.md
└── en/
    └── index.md
```

`Noqaro.Extensibility.Build` 会自动将 `Knowledge/**` 复制到构建输出与 `.noqaro-ext` 扩展包中。

## 文档编写要点

- 每篇 `.md` 顶部通过 YAML Frontmatter 声明 `title`、`summary`、`order` 与 `keywords`。
- 图片引用路径相对于 `Knowledge/` 根目录（例如 `assets/workflow.svg`），禁止使用 `..`。
- 卡片网格、提示块、键帽、图标与 `noqaro://` 深链的完整写法见 [知识库 Markdown 语法参考](../reference/knowledge-markdown.md)。

完整示例：`samples/05-MessagingAndWorkflows`。
