# 图表资产维护

需要导出静态 SVG 的图表源码与配置存放在 `docs/maintenance/diagrams/`，使用 [`@mermaid-js/mermaid-cli`](https://mermaid.js.org/config/mermaidCLI.html)（`mmdc`）生成。`docs/sdk/` 在线文档直接使用 Markdown 原生 `mermaid` 代码块，不在此目录重复保存 `.mmd` 副本。

## 静态图表清单

| 源码文件 | 导出目标 | 用途 |
| :--- | :--- | :--- |
| `module-layers.mmd` | `docs/architecture/assets/module-layers.svg` | 架构总览模块依赖分层图 |
| `workspace-mounts.mmd` | `src/Noqaro.App/Knowledge/assets/workspace-mounts{,-dark}.svg` | 内置知识库工作区挂载与路径变量示意图 |
| `file-recovery-flow.mmd` | `src/Noqaro.App/Knowledge/assets/file-recovery-flow{,-dark}.svg` | 内置知识库外部冲突与崩溃恢复示意图 |

浅色配置 `mermaid.config.json` 与深色配置 `mermaid.dark.config.json` 均固定 `htmlLabels: false`，确保输出标准 SVG `<text>` 节点供 `Noqaro.Resvg` 离线渲染。

## 导出命令

```bash
npx --yes @mermaid-js/mermaid-cli \
  -i docs/maintenance/diagrams/<name>.mmd \
  -o <output-dir>/<name>.svg \
  -c docs/maintenance/diagrams/mermaid.config.json \
  -b transparent
```

导出 `-dark.svg` 时将 `-c` 切换为 `mermaid.dark.config.json`（若 `.mmd` 中声明了浅色 `classDef` 填充色，导出深色版时需同步调整对比度）。在内置知识库中通过 `#only-light` 与 `#only-dark` 关联主题：

```markdown
![工作区挂载示意](assets/workspace-mounts.svg#only-light)
![工作区挂载示意](assets/workspace-mounts-dark.svg#only-dark)
```
