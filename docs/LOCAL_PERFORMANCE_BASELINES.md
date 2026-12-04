# LiberCode 本机性能基线

本报告汇总 B48–B67 功能对齐阶段使用的本机验证，以及可重复的关键路径样本。B42 长正文搜索、B45 Markdown 投影是沿用的历史对照，不是本轮开始时重跑的统一前测。所有样本只使用合成数据，在 Debian 13 x64 云环境、.NET 10 Release 下完成，不访问真实提供方、用户历史或外部服务。不同批次的系统负载、构建版本和缓存状态不同；这些数字用于同机、同夹具复测，不是性能门槛，也不能直接拿来和 macOS、NativeAOT 或 T3 比快慢。

## 构建与无头验证

- B67 最终合并树在云电脑上完成 Release 构建。默认 Core 测试 895 通过、5 个性能用例默认跳过、1 项失败：`OrchestratorToolsDispatchAndCancelThroughHostPipe` 在该受限环境里连接宿主命名管道被拒。这不是该用例通过，也不等同于已验证线上 MCP 通道。
- B67 完整无头运行通过（`SETTINGS_SMOKE_OK`）；覆盖实际窗口、会话输入、跨重启队列及草稿、退出保存，以及桌面/Git 诊断关联。无头通过不等于人工 macOS 验收。
- Release 与无头运行独立于性能样本。不在 GitHub Actions 手动跑基准，也不把共享云电脑上的耗时当作构建通过条件。

## 已测关键路径

下表为耗时 p50 / p95，除备注外，单位是毫秒。搜索每路径预热 32 次、采样 200 次；其余见各行。不同夹具的数字不能直接横向比较。

| 批次及合成夹具 | 路径 | p50 / p95 |
|---|---|---:|
| B52：1,000 会话 / 10,000 消息 | 按 ID 读会话 | 0.103 / 0.222 |
| 同上 | SQLite FTS 单命中 | 0.196 / 0.406 |
| 同上 | SQLite FTS 广泛命中，返回上限 50 | 5.492 / 8.883 |
| 同上 | 内存侧栏元数据排序，单命中 | 4.142 / 7.247 |
| B52：10,000 会话 / 100,000 消息 | 按 ID 读会话 | 0.021 / 0.026 |
| 同上 | SQLite FTS 单命中 | 0.066 / 0.189 |
| 同上 | SQLite FTS 广泛命中，返回上限 50 | 28.725 / 35.101 |
| 同上 | 内存侧栏元数据排序，单命中 | 10.793 / 12.022 |
| B42：600 会话 / 3,000 条长回复，约 856 万字符 | SQLite FTS 长正文尾部短语，选择性命中 | 0.281 / 0.600 |
| 同上 | SQLite FTS 长正文尾部短语，广泛命中且最多 50 条 | 8.541 / 21.244 |
| B45：256 节 Markdown、107,819 UTF-8 字节、2,817 个输出块；24 次预热、120 次采样 | 会话内查找的可见块投影 | 4.242 / 6.419 |
| B50：1,536 条地址，接受、拒绝各 768；24 次预热、120 次采样 | 预览地址校验，毫秒 / 批 | 3.409 / 11.890 |
| B56：Codex、Claude、Pi 共 36 个 JSONL 文件，每文件 120 轮、共 10,116 条记录，2,795,988 UTF-8 字节；3 次预热、12 次采样 | 本机候选扫描，毫秒 / 批 | 101.138 / 146.596 |
| 同上，完整读取后保留 7,200 条消息 | 顺序读取及解析，毫秒 / 批 | 116.930 / 270.560 |

B56 另以全进程 `GC.GetTotalAllocatedBytes` 的精确计数差记录托管分配：扫描 p50 / p95 为 **34,417,672 / 34,428,800 字节/批**，读取解析为 **41,265,496 / 41,273,552 字节/批**。这是阶段内的累计分配，不是存活堆大小、峰值内存或 RSS；并行运行其它测试会污染分配计数。样本不含写 SQLite、实际导入 UI 或远程文件传输。

### B64：新进程启动到首窗

Linux x64 上用已验证的 B63 Release 产物，启动 5 个独立进程，每个使用新的空白资料目录，关闭应用自动检查更新，不配置提供方。Avalonia Headless/Skia 创建真实应用的主窗口并捕获 **1,440 × 900** 首帧。由父进程的单调时钟测量从发起子进程到收到窗口打开/帧就绪标记；峰值 RSS 由 Linux `wait4` 获取，覆盖整个子进程生命期。

| 指标 | 中位数 | 观察范围 |
|---|---:|---:|
| 发起子进程 → 窗口打开（ms） | 2,952.590 | 2,238.426–4,535.623 |
| 发起子进程 → 首个捕获帧（ms） | 3,282.746 | 2,701.719–5,584.004 |
| 子进程峰值 RSS（KiB） | 167,280 | 166,900–169,072 |

这里的“新进程”只保证进程和资料目录重新创建；操作系统文件缓存未清除，部分采样与共享云电脑构建重叠。它包括 .NET 启动、无头绑定、空白本机数据库初始化与渲染，不包括真实桌面的窗口合成、正式入口的单实例分支或 macOS 原生窗口启动。RSS 含原生内存与托管内存，不是托管堆，本报告也没有测稳定运行时内存。该首窗采样独立于下方 Core 性能用例。

### B67：最终串行复测

完整无头回归结束后，六个 opt-in 数据行串行复测均通过。数据仍是合成样本，不用这些差值推断跨平台性能。

| 路径（夹具与上表对应） | p50 / p95（ms） |
|---|---:|
| SQLite FTS 广泛命中上限 50，1,000 会话 | 4.082 / 6.177 |
| SQLite FTS 广泛命中上限 50，10,000 会话 | 33.349 / 44.980 |
| SQLite FTS 长正文尾部短语，选择性命中 | 0.205 / 0.617 |
| SQLite FTS 长正文尾部短语，广泛命中上限 50 | 8.594 / 13.444 |
| 可见 Markdown 块投影 | 3.829 / 9.348 |
| 预览地址校验（每批 1,536 条） | 4.512 / 6.278 |
| 原生历史候选扫描（每批 36 个文件） | 94.762 / 126.910 |
| 原生历史顺序读取及解析（每批 36 个文件） | 107.268 / 256.671 |

原生历史复测扫描阶段累计托管分配 p50 / p95 为 34,499,592 / 34,768,320 字节/批；读取及解析为 41,346,648 / 41,356,888 字节/批。首窗及 RSS 仍以单独的 B64 样本记录，不把这次 Core 复测解释为重测启动。

## 复测

从仓库根目录使用已经还原、构建好的 Release 测试产物；仅在本机需要基线时启用。筛选对应 **6 个**性能测试数据行（会话基准含两个规模）。`-m:1` 限制 MSBuild 并发；将 xUnit 并发另外限制为 1，避免同一进程内其它测试干扰内存样本。

```bash
scratch="$(mktemp -d)"
settings="$scratch/serial.runsettings"
trap 'rm -rf -- "$scratch"' EXIT
cat >"$settings" <<'XML'
<RunSettings>
  <RunConfiguration><MaxCpuCount>1</MaxCpuCount></RunConfiguration>
  <xUnit>
    <ParallelizeTestCollections>false</ParallelizeTestCollections>
    <MaxParallelThreads>1</MaxParallelThreads>
  </xUnit>
</RunSettings>
XML
LIBERCODE_PERF_BASELINE=1 dotnet test tests/LiberCode.Core.Tests -c Release \
  --no-build --no-restore -m:1 -nr:false --settings "$settings" \
  --filter 'FullyQualifiedName~WarmTranscriptLookupAndSidebarRanking|FullyQualifiedName~WarmSqliteSearchInLongTranscripts|FullyQualifiedName~WarmLongMarkdownProjection|FullyQualifiedName~WarmOfflineNormalizationBatch|FullyQualifiedName~WarmNativeHistoryScanAndSequentialRead' \
  --logger 'console;verbosity=detailed'
```

比较时记下应用/程序集提交、操作系统、CPU 可用数、Release 配置、夹具版本、样本数和是否有并行负载。尽量同机串行复跑；不要以一次小于 1 ms 的差异判断扩展性。广泛命中的 FTS 即使只返回 50 条也比单命中重，侧栏内存排序在大列表上是另一条独立路径。Markdown 投影不代表布局或滚动 FPS，地址校验不代表网页加载和媒体解码。原生历史读取解析值得同时观察耗时与累计分配；首窗则应单独测量并在真实 macOS 上另建基线。
