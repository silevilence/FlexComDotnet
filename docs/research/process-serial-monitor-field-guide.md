# 第三方上位机串口监控经验与现场排查指南

适用于现场工程师和维护 .NET Framework 4.0 客户端的开发人员。主要场景是第三方上位机通过串口控制设备，现场人员短时间观察收发，手动导出日志带回分析。少量 TCP 故障单独抓包。整个流程无需向 Admin.NET 上传数据。

本文依据 FlexComDotnet `ba02c04` 的[进程串口监控组件](../../src/FlexCom.ProcessHook/README.md)和仓库已有的虚拟串口验收记录。当前功能仍属实验性。下文的旧系统移植和网络抓包属于建议，未在 XP 或客户生产设备上验证。

## 1. 现场先判断能回答什么问题

| 想知道什么 | 建议从哪里查 | 证据边界 |
|---|---|---|
| 上位机请求写了哪些字节，实际完成多少？ | 看 `WriteAttempt`、`CompletedLength`、`Data` 和 `Integrity` | 写入成功也不能证明设备已收到或执行 |
| 上位机有没有读到应答？ | 看同一会话、同一串口句柄代次的读完成记录 | 缺少读记录时，先排除漏采、筛选和历史淘汰 |
| 线路上究竟有没有应答，帧间隔多长？ | 使用适配电气接口、能区分方向的被动监听设备，测时需硬件时间戳 | API 完成时间包含驱动缓冲和线程调度延迟 |
| 偶发 TCP 超时发生在哪里？ | 用单独的 Wireshark 抓包，结合上位机日志 | 抓包点看到的流量无法单独证明应用已处理请求 |

**最容易误判的一件事是把“没采到 RX”写成“设备没回包”。** 现场只允许中途附加时，报告应写清观察范围，例如“运行中附加，故障时段未观察到读完成记录，仍需线路侧确认”。

### 选择启动方式

- **允许在维护窗口启动上位机**，优先用“启动并监控”。尤其是使用 .NET `SerialPort` 的程序，启动时就应观察异步请求和完成通知。
- **上位机已经在生产，不能重启**，选择“附加”。能看到的记录可帮助定位问题，未观察到的完成次数可能未知。不要为了补日志重启设备或重复执行生产动作。
- **无法确认兼容性或厂商不允许在进程内加载组件**，优先使用厂商诊断日志或合适的外部监听器。标准 Windows 串口通常由上位机[独占打开](https://learn.microsoft.com/en-us/windows/win32/devio/communications-resource-handles)，不要用另一个串口助手抢开同一 COM 口。

### 一次现场采集的顺序

1. 记录故障时间、时区、设备编号、上位机版本和操作现象。确认获准观察的程序，找出真正持有串口的进程。有些窗口把通信交给后台服务，本组件不会自动跟踪子进程。
2. 确认 PID、启动时间和 x86/x64 位数。开始时清空 COM 和搜索条件，方向选全部。附加之前已打开的端口可能显示“未知”，填了 `COM3` 会把这些记录隐藏。
3. 先观察一次正常操作，再记录故障时刻。检查端口或句柄、方向、实际长度和缺口。尽量等到预期的读完成或超时结果出现再停止，停止时仍在途的结果可能不在日志里。
4. 停止监控，确认目标程序仍在正常运行。清空筛选后点“导出可见原始记录…”，保存 JSON。需要解析时另存“导出帧与解析结果…”。**先导出再开下一次会话**，新会话会清空历史。
5. 单独记下启动方式、已知丢弃、历史淘汰、是否截断以及对应时间段。检查文件中是否保留控制记录和能力提示。按现场约定保管原件，对外分享前处理敏感载荷。

## 2. 为什么中途附加会少一条

[2026-11-03 验收](2026-11-03-process-hook-fixes.md)在 Windows 10 19045 虚拟机上使用成对虚拟串口 COM12 ↔ COM22。测试程序为 .NET 10 `SerialPort`，两个端点都在被观察的进程里。每轮双向各传 7 字节，共两写两读。只统计读写，不把控制事件算进去。

| 场景 | 应采读写条数 | x86 实采 | x64 实采 |
|---|---:|---:|---:|
| 启动并监控，单轮 | 4 | 4 条 / 28 字节 | 4 条 / 28 字节 |
| 启动并监控，200 轮 | 800 | 800 条 / 5600 字节 | 800 条 / 5600 字节 |
| 运行中附加，单轮 | 4 | 3 条 / 21 字节 | 3 条 / 21 字节 |
| 运行中附加，200 轮 | 800 | 797 条 / 5579 字节 | 798 条 / 5586 字节 |

直接看 [x86 单轮附加日志](samples/process-hook/2026-11-03/final-v4/managed-x86-attach-1.json)。文件里有四个对象，第一条是“能力提示”，剩下两读一写，少了一次写完成。所有记录的 `DroppedRecords` 都为零。业务端实际收发成功。

原因是上位机的线程可能在附加前就进入了异步完成等待。采集端无法回溯那次调用，甚至没有机会计数。**已知丢弃为零，只能说明已统计的环节没有报告丢弃。** [最终批次](samples/process-hook/2026-11-03/final-v4/finished.txt)仍有四项失败，均为上述两个架构的附加用例。不能用启动模式的成功结果替代附加验收，也不能把这些数字当作其他上位机的固定漏采率。

## 3. 代码在哪里，哪些 API 负责什么

当前实现由 .NET 10 控制端、与目标位数匹配的原生助手和使用 Microsoft Detours 的 C++ DLL 组成。所选进程内产生记录，控制端从共享内存读取，最后由界面筛选和导出。无需 FlexCom 的串口监控内核驱动，设备自身的串口驱动仍须正常工作。

| 环节 | 当前使用的 API 或结构 | 维护要点 |
|---|---|---|
| 进程身份 | `GetProcessTimes`、`IsWow64Process2` | PID 可能复用，同时核对创建时间。按目标程序位数选组件，不能只看 Windows 位数 |
| 打开、识别、关闭 | `CreateFileA/W`、`GetFileType`、`GetCommState`、`CloseHandle` | 文件读写 API 也用于普通文件。先判断字符设备，再确认能读取串口状态。句柄重开时换代，附加前的名称可能未知 |
| 读写提交 | `ReadFile`、`WriteFile`、`OVERLAPPED` | 同步操作按实际完成长度记账。异步提交仍可能等待完成。写入尝试与实际数据分开保留 |
| 查询完成 | `GetOverlappedResult`、`GetOverlappedResultEx` | 查询未完成、等待超时或等待被打断都不能据此认定底层收发已结束 |
| I/O 完成端口（IOCP） | `CreateIoCompletionPort`、`GetQueuedCompletionStatus`、`GetQueuedCompletionStatusEx`、`SetFileCompletionNotificationModes` | 区分单项、批量和抑制完成通知的情况。批量返回成功仍要逐项看状态 |
| 回调完成 | `ReadFileEx`、`WriteFileEx` | 每个业务回调只交付一次。嵌套调用不能重复计为两笔收发 |
| 配置与控制 | `GetCommState`、`SetCommState`、`DCB`、`GetCommTimeouts`、`SetCommTimeouts`、`COMMTIMEOUTS`、`EscapeCommFunction` | 只报告观察到的配置。设置 DTR/RTS 成功不能证明线路电平 |
| 等待、清空和取消 | `WaitCommEvent`、`PurgeComm`、`CancelIo`、`CancelIoEx` | 控制事件与业务字节分开。取消请求的调用结果和读写最终状态分开判断 |
| 调用语义 | `GetLastError`、`SetLastError` | 保持原调用的返回值和错误状态。成功时错误码可能是旧值 |
| 记录传输 | `MemoryMappedFile`、`OpenFileMappingW`、`MapViewOfFile`、互斥量、会话号 | 两端按固定布局交换数据，仅传字节副本。每次连接核对版本、记录大小和会话 |

查源码时，可按问题直接定位。

- **身份和生命周期**见 [ProcessMonitorTargets.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/Services/ProcessMonitorTargets.cs)、[Helper.cpp](../../src/FlexCom.ProcessHook/Helper.cpp) 和 [ProcessMonitorSession.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/Services/ProcessMonitorSession.cs)。
- **串口识别和异步完成**见 [Hook.cpp](../../src/FlexCom.ProcessHook/Hook.cpp) 的 `Serial`、`ImmediateResult`、`CompletePending` 和 `HookWaitComm`。回归用例在 [HookContractTests.cpp](../../tests/FlexCom.ProcessHook.Tests/HookContractTests.cpp)。
- **共享内存和丢弃标记**见 [Shared.h](../../src/FlexCom.ProcessHook/Shared.h)、[NativeProcessMonitorTransport.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/Services/NativeProcessMonitorTransport.cs) 和 [ProcessMonitorRecordStream.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/Services/ProcessMonitorRecordStream.cs)。
- **筛选、组帧和导出**见 [ProcessMonitorViewModel.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/ViewModels/ProcessMonitorViewModel.cs) 及[托管测试](../../tests/FlexComDotnet.Tests/Features/ProcessMonitor/)。

## 4. 实现中踩过的坑

### 一次写入 7 字节，为什么日志曾经只显示 4 字节？

[修复记录](2026-11-03-process-hook-fixes.md)里有个典型故障。写操作马上返回成功，但另一个线程已经取走完成包，随后 `WaitCommEvent` 又用了同一块 `OVERLAPPED` 内存。采集端再去查旧地址，读到的是控制事件的 4 字节结果。那次业务写入实际上完成了 7 字节。

由此得到几条维护原则。

- **提交和完成分开。** [ReadFile](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-readfile) 返回 `FALSE` 且错误为 `ERROR_IO_PENDING` 时，请求仍在进行。不要提前把读缓冲区记成 RX。请求写 8 字节、只成功完成 5 字节时，`WriteAttempt` 可以保留 8 字节，`Data` 只取实际完成的 5 字节。
- **每次完成只归属一个请求。** 同一内存地址可重复使用。结合句柄代次、请求 ID 和会话判断。读完成时在仍能确认归属的阶段复制数据，再交给下游。归属不明就报告缺口，不能把新请求的数据记给旧请求。
- **不能假定每次成功都有完成包。** [事件句柄低位](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getqueuedcompletionstatus)和[完成通知模式](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setfilecompletionnotificationmodes)会影响通知。当前实现记录提交时的模式。使用[批量完成](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getqueuedcompletionstatusex)时按每项的 `lpOverlapped` 检查状态。
- **观察范围有限。** 仅等待事件后直接检查 `OVERLAPPED.Internal`、线程池 I/O 回调、直接 NT 调用、跨进程复制句柄等路径不能保证完整。停止监控会保留目标进程，DLL 也会驻留到目标退出，以免破坏在途回调。升级后应等到获准的维护窗口再重启目标。

### 队列只用了 19 格，为什么会丢 614 条？

旧版 x64 的 30 秒基线里，业务完成 7440 次，采到 6826 次，队列峰值仅 19/256。生产者当时采用零等待，遇到消费者持锁就会丢失观察。扩大队列对这种情况没有帮助。详见[基线与计数口径](2026-11-03-process-hook-fixes.md)。

当前版本缩短消费者持锁时间，环形队列至多分两段复制，解码和界面分发放到锁外。生产者等待参数为 10 ms，调度可能让实际耗时更长。排障时分别看以下四类现象。

| 现象 | 怎么判断 |
|---|---|
| 没进采集队列 | 看 `SnapshotContention`、`PublishContention`、`CompletionContention` 和 `QueueFull`。结合 `QueueHighWater` 区分争锁与队列满 |
| 无法追踪对应操作 | 看 `HandleCapacity`、`PendingCapacity`、`AmbiguousCompletion`。`RetirementCapacity` 是退化警告，`NotificationLoss` 是通知丢失，不能重复加到丢弃数上 |
| 记录在，但载荷不全 | 每条最多保留 1024 字节实际数据和 1024 字节写入尝试。对照 `Integrity` 和原始长度判断截断 |
| 记录曾经出现，导出时找不到 | 默认只保留最近 10000 条原始记录和 2000 个派生帧。另查界面的淘汰计数及筛选条件 |

`DroppedRecords` 是累计值，不能把每行相加。共享内存 ABI v4 头部 176 字节（含 104 字节诊断区），每条记录 2464 字节，队列 256 条。修改布局须同时核对原生结构、托管读取偏移与合约测试，不能混用新控制端和旧驻留 DLL。

### 日志和组帧容易看错的地方

- 界面可显示 HEX，原始 JSON 里 `Data` 和 `WriteAttempt` 是 Base64。样本中的 `AAECf4D+/w==` 解码为 `00 01 02 7F 80 FE FF`。按二进制保留零字节，别把它当普通字符串。
- 一次读可能只含半帧，也可能含多帧。当前提供显式定长组帧，按会话、进程身份、句柄代次和方向隔离。遇到缺口、失败或截断要中断拼接。组帧使用保留的全部记录，原始列表的筛选不会限制组帧范围。
- 例如常见 Modbus RTU 读两个寄存器，请求 8 字节，正常应答 9 字节，异常应答还会更短。把帧长统一设成 8 很容易错位。优先保留原始记录，离线根据功能码、长度和 CRC 核对边界。不能拿 API 时间戳精确还原 RTU 线路静默时间。

## 5. XP 兼容性与 API 替代方案

**XP SP3 有基本串口收发能力，但当前助手和 DLL 无法直接在 XP 上运行。** [微软兼容表](https://learn.microsoft.com/en-us/dotnet/framework/install/on-windows-and-server)列出 XP SP3 可运行到 .NET Framework 4.0.3。这个结论适用于旧业务程序。当前 FlexCom 控制端依赖 .NET 10，原生组件还有各自的 Windows 版本要求。

建议保留现有 x86 业务程序，只增加按需打开本地诊断工具的入口。先用目标系统副本验证程序能加载、能收发、停止后业务正常，再投入界面工作。独立工具能隔离界面和导出故障，进程内组件仍可能影响上位机。

### 5.1 XP 上可以保留的部分

| 观察内容 | XP 已有的接口 | 对串口监控的意义 |
|---|---|---|
| 端口身份和配置 | `CreateFileA/W`、`CloseHandle`、[GetCommState](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getcommstate)、`SetCommState`、`GetCommTimeouts`、`SetCommTimeouts` | 可跟踪打开、关闭和参数变化。中途附加仍可能不知道 COM 名称 |
| 同步、重叠和回调收发 | [ReadFile](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-readfile)、`WriteFile`、`ReadFileEx`、`WriteFileEx` | 可分别记录提交与完成。名称带 `Ex` 的接口也可能支持 XP |
| 异步完成 | [GetOverlappedResult](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getoverlappedresult)、`CreateIoCompletionPort`、[GetQueuedCompletionStatus](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getqueuedcompletionstatus) | 可观察完成查询和单项 IOCP。第 4 节的复用、去重和缺口规则仍然适用 |
| 事件和控制 | `WaitCommEvent`、`EscapeCommFunction`、`PurgeComm`、`CancelIo` | 仍须分开记录控制事件、取消请求和最终完成 |

### 5.2 XP 缺少哪些 API，应该怎样处理

以下是移植建议。观察第三方程序时，按它实际调用的接口记录。表中的“保留”表示覆盖旧系统已有的路径，不改变上位机发起的操作。

| 当前依赖及最低客户端版本 | XP 适配建议 | 需要验证的差异 |
|---|---|---|
| [CancelIoEx](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-cancelioex) · Vista | 保留 [CancelIo](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-cancelio) 的观察 | 仅取消调用线程在该句柄上发起的挂起操作。无法等价替换跨线程或按请求取消 |
| [GetQueuedCompletionStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getqueuedcompletionstatusex) · Vista | XP 覆盖单项 `GetQueuedCompletionStatus` | 没有该批量接口。仍要区分等待超时与取到失败的完成包 |
| [SetFileCompletionNotificationModes](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-setfilecompletionnotificationmodes) · Vista | XP 不依赖此接口设置的跳过成功通知模式 | 仍要考虑 `OVERLAPPED.hEvent` 低位抑制通知，不能假定必有完成包 |
| [GetOverlappedResultEx](https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-getoverlappedresultex) · Windows 8 | XP 覆盖 `GetOverlappedResult` | 普通版没有相同的超时和可警报等待参数。不能主动增加阻塞等待 |
| [GetTickCount64](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount64) · Vista | 采集端存活检查可用 [GetTickCount](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount)，按无符号差值判断短时间间隔 | 约 49.7 天回绕。不能照搬 `now >= next` 的绝对截止值比较，需测试跨回绕后仍能发现采集端退出 |
| [GetSystemTimePreciseAsFileTime](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-getsystemtimepreciseasfiletime) · Windows 8 | 日志时间可用 [GetSystemTimeAsFileTime](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-getsystemtimeasfiletime) | 精度降低，多条记录可能同一时间。保留 `Sequence` 表示发布顺序，不能据此推断物理线序 |
| [SRW 锁](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-acquiresrwlockexclusive) 和 [InitializeCriticalSectionEx](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-initializecriticalsectionex) · Vista | 进程内锁可评估 `CRITICAL_SECTION` 和 [InitializeCriticalSection](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-initializecriticalsection) | 共享读变为互斥访问。重测并发延迟和丢弃，不能用进程内临界区替代跨进程队列互斥量 |
| [IsWow64Process2](https://learn.microsoft.com/en-us/windows/win32/api/wow64apiset/nf-wow64apiset-iswow64process2) · Windows 10 1709 | 在限定 x86/x64 的环境中，结合 [GetNativeSystemInfo](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-getnativesysteminfo) 和 [IsWow64Process](https://learn.microsoft.com/en-us/windows/win32/api/wow64apiset/nf-wow64apiset-iswow64process) | 控制端和助手都需要适配。返回“未运行于 WOW64”不能单独证明目标是 x64，详见第 6 节 |

### 5.3 为何改完源码仍可能启动失败

本次用 `dumpbin /headers` 和 `dumpbin /imports` 检查本地已有的 `src/FlexCom.ProcessHook/artifacts/x86/` 产物。两个文件的操作系统版本和子系统版本字段均为 `6.00`。除上表中的调用外，导入表还有以下依赖。

| x86 文件 | 额外的静态导入 |
|---|---|
| `FlexCom.ProcessHook.dll` | `FlsAlloc`、`FlsFree`、`FlsGetValue`、`FlsSetValue`、`InitializeCriticalSectionEx` |
| `FlexCom.ProcessHook.Helper.exe` | 同上，另有 `LCMapStringEx` |

这些依赖可能由运行库或第三方库引入。微软列出的 [FlsAlloc](https://learn.microsoft.com/en-us/windows/win32/api/fibersapi/nf-fibersapi-flsalloc) 和 [LCMapStringEx](https://learn.microsoft.com/en-us/windows/win32/api/winnls/nf-winnls-lcmapstringex) 最低客户端均为 Vista。即使运行时从不走相关分支，缺少静态导入也可能让加载先失败。单改版本字段无法解决依赖问题。

交付前核对[原生构建配置](../../src/FlexCom.ProcessHook/Build-Hook.ps1)、编译工具链、运行库、第三方依赖和许可证，并复查实际交付文件。托管端也要处理 `Process.WaitForExitAsync`、`Task.WaitAsync` 等 .NET Framework 4.0 没有的调用。若旧系统无法通过加载和业务稳定性验收，现场改用外部串口监听。

## 6. 32 位主程序怎样监控 64 位上位机

**主程序可以保持 x86。助手和 DLL 按目标进程的实际位数配套选择。** [Windows 对不同位数 DLL 的限制](https://learn.microsoft.com/en-us/windows/win32/winprog64/running-32-bit-applications)意味着 x86 主程序不能在自身进程中直接执行 x64 DLL。项目通过独立助手和[跨进程通信](https://learn.microsoft.com/en-us/windows/win32/winprog64/interprocess-communication)分工，主程序只接收记录、展示和导出。

| Windows 架构 | 主程序 | 实际通信进程 | 选择的助手和 DLL |
|---|---|---|---|
| 32 位，如 XP SP3 x86 | x86 | x86 | `ProcessHook/x86/`，XP 需单独适配 |
| 64 位 x64 | x86 | x86，运行于 WOW64 | `ProcessHook/x86/` |
| 64 位 x64 | x86 | x64 | `ProcessHook/x64/` |

32 位 Windows 无法运行 x64 目标。表中仅说明位数配对，Windows 7 等旧系统仍要另查第 5 节的系统依赖。

### 6.1 选择目标和传输记录时的注意事项

1. **区分系统、主程序和目标进程。** `IntPtr.Size` 只说明当前进程位数。在旧版 x86/x64 Windows 上先确认系统架构。原生 x86 系统上目标为 x86。原生 x64 系统上，`IsWow64Process` 调用成功后，输出为真表示 x86，为假表示 x64。调用失败、目标已退出或架构未知时停止选择，不能默认按 x64 处理。
2. **按真正收发数据的进程判断。** 32 位界面可能把通信交给 64 位服务。附加时核对 PID 和创建时间。启动托管程序时还要看 `AnyCPU`、强制或首选 32 位标记，不能只看 PE 文件头。项目判断逻辑见 [ProcessMonitorTargets.cs](../../src/FlexComDotnet.Core/Features/ProcessMonitor/Services/ProcessMonitorTargets.cs)。
3. **组件成对交付。** 两个目录分别放同一版本、相应位数的 `FlexCom.ProcessHook.Helper.exe` 和 `FlexCom.ProcessHook.dll`。缺少 x64 组件时明确提示，不能退回 x86 组件。注意目标内可能仍驻留旧版 DLL。
4. **共享内存使用固定布局。** [Shared.h](../../src/FlexCom.ProcessHook/Shared.h) 中的句柄标识、请求号和时间均为 64 位。x86 端也按 64 位读取，避免转成 32 位指针或整数。只传数据副本，不传目标缓冲区地址。两端核对 ABI 版本、字段偏移、对齐及记录大小。
5. **限制内存占用。** x86 主程序的地址空间有限。保留有上限的历史队列，长时间采集时检查界面和导出 JSON 的内存峰值。界面筛选不会减少底层采集量。

### 6.2 哪些组合已经验证

[历史回归记录](2026-11-03-process-hook-fixes.md)显示，x86 和 x64 托管宿主分别对 x86、x64 测试目标通过了启动、附加、停止、重新附加、目标退出和共享内存记录传输测试。[宿主测试](../../tools/ProcessMonitor.HostTests/Program.cs)使用专用工作进程和合成记录验证跨位数传输。它没有操作物理串口。

因此，x86 主程序管理 x64 目标的架构已有项目依据。XP、.NET Framework 4.0 和客户上位机仍需分别验证。第 2 节的中途附加漏采风险在位数匹配后依然存在。

## 7. 少量 TCP 故障怎样抓包

建议让串口工具保持精简，网络问题单独使用 Wireshark。以下以获准诊断的上位机 `192.168.1.10` 和 PLC `192.168.1.20` 为例。端口 `502` 仅用于已确认的 Modbus TCP，厂商协议按实际端口替换。

1. **确认连接。** 在上位机上核对 PID、本地 IP 和端口、远端 IP 和端口并记录时间。Windows 的 [IPv4 TCP 连接表](https://learn.microsoft.com/en-us/windows/win32/api/tcpmib/ns-tcpmib-mib_tcptable_owner_pid)可以关联进程。镜像包里没有 Windows PID，连接重建后本地端口也可能变化。
2. **选择抓包位置。** 已有受支持抓包环境时，选择通往 PLC 的网卡。XP 现场优先用交换机[双向端口镜像](https://www.cisco.com/c/en/us/td/docs/switches/lan/c9000/mgmt/management-configuration-guide/span.html)，把上位机端口的收发流量复制给独立诊断电脑。普通交换机上随便找个空口通常看不到这段单播。[Npcap](https://npcap.com/) 不支持 XP，[WinPcap](https://www.winpcap.org/) 已停止维护。
3. **先限制采集范围。** 复现前启动，覆盖一次正常交换和故障时间段，保存原始 `.pcapng`。仅显示过滤不会减少文件里保存的其他流量。
4. **按连接复盘。** 找到故障时刻的 TCP 流，用“追踪 TCP 流”检查请求和应答。一个 TCP 段可能包含多条协议消息，一条消息也可能跨段，先[重组](https://www.wireshark.org/docs/wsug_html_chunked/ChAdvReassemblySection.html)再判断。Modbus TCP 可结合事务标识和功能码匹配应答。TCP ACK 只能说明对端 TCP 栈确认了字节，不能说明 PLC 应用已执行命令。

| 使用位置 | 示例 | 用途 |
|---|---|---|
| [捕获过滤器](https://www.wireshark.org/docs/wsug_html_chunked/ChCapCaptureFilterSection.html)，开始前 | `host 192.168.1.10 and host 192.168.1.20 and tcp` | 只保存两端间的 TCP 通信，端口已确认可再加 `and port 502` |
| [显示过滤器](https://www.wireshark.org/docs/wsug_html_chunked/ChWorkBuildDisplayFilterSection.html)，打开文件后 | `ip.addr == 192.168.1.20 && tcp.port == 502` | 看指定设备和端口 |
| [TCP 流过滤](https://www.wireshark.org/docs/dfref/t/tcp.html) | `tcp.stream == 3` | 只看一次连接，把 3 换成实际流编号 |
| 同一流的异常线索 | `tcp.stream == 3 and (tcp.analysis.retransmission or tcp.flags.reset == 1)` | 定位疑似重传或连接复位，再检查前后报文和抓包端丢包情况 |

重传标记本身不足以判定线缆故障。若通信使用 [TLS](https://wiki.wireshark.org/TLS)，普通抓包通常只能分析连接、时序和密文长度，业务内容应结合厂商诊断日志。现场只做被动观察，避免向运行中的设备重放控制报文。

## 8. 移植或修改后的验收清单

- [ ] 在 XP SP3 x86 系统副本检查助手和 DLL 能否加载，验证计时回绕、并发锁竞争、采集端退出。记录 OS、运行库和最终产物版本。
- [ ] 在 x64 Windows 上用 x86 主程序分别观察 x86 和 x64 测试目标。核对目标身份、组件位数、64 位字段及缺口位置，再验证缺组件和版本不匹配时能明确报错。
- [ ] 在专用测试环境分别覆盖目标位数、启动与附加、先开口与后开口、关闭重开、两个串口同时通信。物理设备与虚拟串口分别记录结果。
- [ ] 每轮载荷包含方向和轮次，逐字节比较业务端与观察端，核对漏采、重复、错序和跨句柄混入。重复发送同一串字节会掩盖错配。
- [ ] 覆盖同步、挂起、立即完成、回调、取消、超时、控制事件复用、超过 1024 字节和队列压力。检查业务返回值、错误码和回调次数。
- [ ] 比较开关监控前后的业务吞吐、延迟和内存。停止后目标继续通信，重新附加时旧请求不能混进新会话。
- [ ] 验证导出文件能离线还原字节、识别能力提示和缺口。保留失败样本，分开写明业务收发结果和采集完整性。

现有[自动测试及虚拟机验收说明](../../src/FlexCom.ProcessHook/README.md)列出了测试入口。专用串口验证器会清空缓冲区并发送测试数据，只能接测试端口。已有结果不覆盖 XP、客户物理线路或所有第三方通信库。
