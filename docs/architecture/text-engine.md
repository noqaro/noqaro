# 文本引擎（`Noqaro.Text`）

`Noqaro.Text` 是独立的不可变 .NET UTF-8 文本引擎，仅依赖 .NET 基础库，由 5 个可组合原语构成：

| 类型 | 定位 | 复杂度 |
| :--- | :--- | :--- |
| `SumTree<TItem, TSummary>` | 持久化高度平衡 B+Tree，支持幺半群摘要与边界合并 | `O(log N)` 查找、分裂与拼接 |
| `Rope` | 不可变 `\n` 规范化 UTF-8 文本序列，带同态滚动哈希 | `O(1)` 快照与哈希；`O(log N)` UTF-8 / UTF-16 / `(Line, Column)` 换算 |
| `ChangeSet` | 规范化、满足结合律且严格可逆的文本变换（`C^-1 ∘ C = id`） | `O(log K)` 坐标映射 |
| `CollaborativeBuffer` | 游程压缩的 Fugue 序列 CRDT，支持因果乱序缓冲、逻辑 `Anchor` 与按副本选择性撤销/重做 | `O(log F)` 锚点解析；`O(k log F)` 选择性撤销 |
| `EditorState` & `EditorReducer` | 纯函数无头多光标编辑状态机 `(EditorState, EditorCommand) -> (EditorState, EditorOutcome, Effects)` | 确定性、零 UI 可测 |

## 核心不变量

- 内存文本始终为合法 UTF-8 且统一使用 `\n` 换行；`TextFileCodec` 负责 BOM/编码检测、二进制拒收以及写回磁盘时的原始编码与 LF/CRLF 还原。
- `SelectionSet` 通过 `Canonicalize` 构造期强制保证选区非空、严格有序且两两不重叠。
- `Rope.ReadChunkAt(ByteOffset)` 为流式解析器提供零拷贝的 `ReadOnlyMemory<byte>` 切片。
