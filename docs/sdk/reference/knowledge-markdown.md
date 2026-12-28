# 知识库 Markdown 语法参考

Noqaro 应用内知识库由 `Noqaro.Controls.Markdown` 渲染。除标准 CommonMark 与 GFM（表格、任务列表、删除线、围栏代码块）外，还支持以下扩展语法。

## 1. Frontmatter 元数据

每篇 `.md` 文档顶部通过 YAML Frontmatter 声明目录与搜索元数据：

```yaml
---
title: 工作区与路径变量
summary: 在单个工作区中组合多个目录，通过路径变量实现跨设备迁移。
order: 10
keywords: [工作区, 挂载, 路径变量]
---
```

| 字段 | 必填 | 说明 |
| :--- | :---: | :--- |
| `title` | 是 | 目录树与页面标题 |
| `summary` | 否 | 搜索结果中展示的简短摘要 |
| `order` | 否 | 同级目录排序权重（升序，默认按文件名排序） |
| `keywords` | 否 | 额外搜索关键词列表 |

## 2. 图片与静态资源

所有图片必须随扩展打包存放在 `Knowledge/assets/` 下，引用路径**相对于 `Knowledge/` 根目录**（支持子目录，不支持 `..` 与 `http://` / `https://` 外部网络图片，确保离线可用与隐私边界）：

| 类别 | 支持格式 | 推荐场景 |
| :--- | :--- | :--- |
| **静态位图** | `.png`、`.webp`、`.jpg` / `.jpeg`、`.bmp`、`.ico` | 界面截图（优先 `.png` / `.webp`） |
| **矢量图** | `.svg`（由 `Noqaro.Resvg` 渲染） | 架构图、流程图、Mermaid 导出图 |
| **动图** | `.gif`、动态 `.webp`（由 `SKCodec` 驱动，滚出视口自动暂停） | 交互步骤录屏与简短动效演示 |

```markdown
![架构示意](assets/workflow.svg)
![界面截图](assets/zh-Hans/overview.png)
![操作演示](assets/demo.gif)
```

### 亮色 / 暗色主题图片切换

在图片 URL 末尾添加 `#only-light` 或 `#only-dark`，即可按当前工作台主题自动切换图片：

```markdown
![工作区总览](assets/zh-Hans/overview.png#only-light)
![工作区总览](assets/zh-Hans/overview-dark.png#only-dark)
```

## 3. 提示块与折叠块（Admonitions）

使用 `!!!` 创建常驻提示块，使用 `???`（默认折叠）或 `???+`（默认展开）创建可折叠块，正文需缩进 **4 个空格**：

```markdown
!!! tip "快捷键提示"
    按 ++ctrl+f++ 在当前文档内查找。

??? note "点击展开补充说明"
    这里的内容默认收起，适合放进阶细节。
```

支持的类型：`note`、`info`、`tip`、`warning`、`danger`。

## 4. 卡片网格（Card）

连续的 `::: card` 块会自动按 `cols`（`1`–`4`）排布为网格，正文缩进 **4 个空格**：

```markdown
::: card "工作区与路径变量" { icon=Nodes_Folder href=workspaces.md cols=2 }
    在单个工作区组合多个目录，支持路径变量与可迁移清单。
```

| 属性 | 说明 |
| :--- | :--- |
| `icon` | `IntellijIcon` 枚举名称（大小写不敏感，如 `Nodes_Folder`、`General_Settings`） |
| `href` | 可选点击跳转目标，支持相对 `.md` 路径或 `noqaro://` 深链 |
| `cols` | 网格列数，取值 `1`–`4` |

## 5. 选项卡面板（Tabs）

连续的 `=== "标题"` 块会自动合并为可切换的 Tab 面板，正文缩进 **4 个空格**（仅建议用于真正需要并列对比的多段内容）：

```markdown
=== "Windows"
    使用 `dotnet build` 编译。

=== "macOS / Linux"
    使用 `dotnet build -r osx-arm64` 编译。
```

## 6. 键帽与行内图标

- **键帽**：使用 `++...++` 包裹组合键（自动规范化 `ctrl`、`alt`、`shift`、`cmd`、`enter`、`esc`、`tab`、`up`/`down`/`left`/`right` 等），符号键直接写字符：
  - `++ctrl+shift+p++`、`++ctrl+,++`、`` ++ctrl+`++ ``
- **行内图标**：使用 `:icon-<IntellijIcon>:`，例如 `:icon-Nodes_Folder:`、`:icon-General_Search:`。

## 7. 深链路由（`noqaro://`）

| 路由 | 行为 |
| :--- | :--- |
| `noqaro://command/<owner>/<local-name>` | 执行已注册的 UI 命令（跨扩展调用会弹出确认框） |
| `noqaro://settings/<owner>/<page-id>` | 打开并定位到指定设置页 |
| `noqaro://extensions` | 打开扩展管理面板 |
| `noqaro://kb/<owner>/<topic>#<anchor>` | 跳转到指定扩展的知识库文档与锚点 |
