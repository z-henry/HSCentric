# HSCentric.Probe 中控探针

`HSCentric.Probe.dll` 是 `HSCentric.exe` 配套的游戏状态探针，作为独立的 BepInEx 插件运行。插件与 Harmony 共用标识 `local.hscentric.probe`。中控启动游戏时为该进程分配一个新会话。插件只在收到启动参数后连接本机中控，单独打开游戏时不连接、不注册观察器。多个账号共用一个 TCP 监听端口。HsMod 的网站端口和战网 Agent 的升级接口保持原样。

## 安装和回退

中控版本为 6.2.4.0，探针版本为 1.0.3，通信协议版本为 1。更新包不含账号配置、游戏文件、BepInEx 或第三方运行库。

**仅升级探针**　已运行 6.2.4.0 的中控无需重启。把原探针备份到插件目录之外，替换 `Hearthstone\BepInEx\plugins\HSCentric.Probe.dll`。已启动的游戏进程仍使用旧版，下一次启动时加载新版。需要回退时恢复原 DLL。

**同时升级旧中控和探针**　使用含 `HSCentric-WEB` 的完整包，按以下步骤操作。

1. 在维护时段停止中控和受管炉石进程。普通模式启动中控时会清理已有的受管进程，正在进行的对局会中断。
2. 备份原中控目录、`HSCentric.exe.config` 和已有同名 DLL。保留旧配置中的账号、暂停计时、端口、时段和历史统计。
3. 将包内 `HSCentric-WEB` 的内容复制到中控目录。现有服务器的路径为 `C:\script\HSCentric-WEB`。
4. 将 `Hearthstone\BepInEx\plugins\HSCentric.Probe.dll` 放入每个炉石安装目录的 `BepInEx\plugins`，同一安装只留一份探针。若试用过早期联调包，先将旧探针 DLL 移出整个 `BepInEx/plugins` 目录，防止同时加载。现有路径为 `C:\Program Files (x86)\Hearthstone\BepInEx\plugins\HSCentric.Probe.dll`。不需要替换 HsMod、酒馆插件或游戏自带 DLL。
5. 使用原有方式启动中控。运行记录中应有 `[Probe] 已监听 127.0.0.1:17322`。在账号详情里检查「探针状态」、最近上报时间和战令。先观察一个账号从登录到大厅、匹配、结算及经验变动，再核对多账号隔离。实机验证时无需主动触发封禁。
6. 若需回退，停止中控和受管游戏，恢复之前的中控与插件备份。回退旧配置会回到备份时的经验与暂停时间，请先保存联调期间的配置副本。

默认不需要新增配置。若端口已占用，可在中控 `HSCentric.exe.config` 的 `appSettings` 中设置下列值并重启中控。可选范围 1024 到 65535，应避开 Web 和各账号的 HsMod 端口。只绑定回环地址，无需对局域网开放该端口。

```xml
<add key="probe_port" value="17322" />
```

## 上报与查询

| 消息 | 处理方式 |
| --- | --- |
| `Register` | 进程启动或重连时注册。校验账号 ID、PID、一次性启动会话 ID 和随机凭据。新连接取代旧连接。 |
| `Login` | 登录阶段变化或收到明确的认证失败码时上报。以游戏的登录完成事件或已登录网络状态确认成功，无需等待启动界面流程结束。 |
| `Status` | 每 3 秒上报一次完整可用状态。注册成功、场景、登录、战令等变化时尽快上报。含主线程帧号和采集时间。 |
| `XpGain` | 只观察游戏已取出的全球战令通知。携带最新一笔区间、同一会话各来源累计值及进度。 |
| `MatchEnd` | 观察到对局进入结算时上报。统计本次进程观察到的结算次数。 |
| `Error` | 已知的断线等异常。仅凭断线不推断封禁。 |
| `Ack` | 注册和重要事件处理完毕后确认。普通 `Status` 可被更新的状态替代。 |

传输使用四字节大端长度和 UTF-8 JSON，单帧上限 64 KiB。所有连接由游戏插件发起。工作线程按 1、2、5、10 秒退避重连，注册后请求新状态。每次启动独立编号，按会话和 `seq` 忽略重复事件。待发队列最多 512 条。长时间离线时优先保留登录类事件，丢失的经验明细可通过后续累计值对账。队列仅在内存中，进程退出后无法重放未送达的明细。

中控通过子进程环境变量 `HSCENTRIC_PROBE_PORT`、`HSCENTRIC_PROBE_ACCOUNT`、`HSCENTRIC_PROBE_SESSION`、`HSCENTRIC_PROBE_KEY` 传入启动信息。探针读取后清除这些变量。凭据只随注册消息发送，不写入网页、配置或运行记录。回环通信只适用于中控和游戏在同一台受信任主机上的部署。

- Web 的 `GET /api/state` 返回 `accounts[].gameStatus`，含 `connected`、`fresh`、`lastFrameAt`、登录、场景、模式、战令进度、可用的评分和段位、本次结算次数及错误码。`running` 表示受管进程存活。账号调度状态和插件连接状态分开显示。
- `GET /api/accounts/{id}/statistics` 提供历史和按日统计。页面的经验来源默认只选对局，勾选全部五项可核对总增量。
- 首次启动前 15 秒显示启动中。连接断开或主线程超时显示未知。保持连接但超过 60 秒没有新帧显示疑似卡死。至少 180 秒没有新帧且对应进程窗口无响应时，才由这项检测结束进程。安全模式不启动游戏或探针监听。
- 客户端有时只显示通用登录失败，游戏的 `Network` 回调也可能收不到原始错误。探针 1.0.3 在 `BattleNetCSharp.EnqueueErrorInfo` 入队时额外观察 `Auth / Auth_Logon / ERROR_GAME_ACCOUNT_SUSPENDED`（53）。这个观察器不消费错误，与原有回调共用一次失败上报。登录时间过长、心跳或通用错误都不能证明封禁。
- 只有已验证的 `Login` 失败消息携带 `ERROR_GAME_ACCOUNT_SUSPENDED` 才触发 24 小时封禁暂停。这个时间是中控的重试时间，官方解封时间未知。普通登录失败只结束本次进程，`ERROR_BAD_VERSION` 转入已有的 Agent 更新流程。
- 旧版采集所依赖的游戏、战网、HearthBuddy、酒馆和佣兵日志不再读取。中控运行记录、插件配置读写仍保留。插件能够看到游戏主线程和客户端公开状态，无法单靠这些数据判断外部 HearthBuddy 的内部错误。

## 经验对账

游戏提供全球战令的 ID、等级、当前等级经验与等级表。插件用同一战令此前等级的升级成本之和加当前经验，得到 `totalXp`。不混入酒馆通行证或活动通行证。

1. 首次有效数据、战令 ID 改变和重置统计后先建基线。同一战令只累计正向进度差。已结算的进度、来源累计和待归类区间随账号配置保存。
2. 通知只负责归类。某次进度增加 1000 点而没有明细时先记 1000 点来源未知。随后收到对应任务明细时转为任务 1000 点，总量不再增加。
3. `lastGainSeq` 和 `sessionXp` 让后续状态可以补回漏掉的分类。重复和重叠区间不会重复记账。因错过原始通知而无法确认的来源继续为未知，不并入对局。
4. 游戏重启后，同一战令新的累计值可补上停机前未送达的进度。跨日缺口若不能证明归属日期，只计入历史累计。断线区间、进程重启和超过 15 秒的采样间隔不累计运行时间。未采到任何有效基线或战令已经切换时，无法推算旧战令漏掉的尾段。

## 构建与验证

在中控仓库根目录运行。需安装 Visual Studio 或 Build Tools、.NET 桌面开发和 .NET Framework 4.8 targeting pack。默认从同级 `HsMod\HsMod` 引用 `BepInExCore`、`LibHearthstone` 和 `UnstrippedCorlibUinx`。可用 `-HsModDir` 指向其他引用目录，`-SkipPlugin` 仅编译中控。

```powershell
.\scripts\build.ps1
.\scripts\test-account-pause.ps1
.\scripts\test-daily-statistics.ps1
.\scripts\test-agent-update.ps1
node .\scripts\test-daily-webui.cjs
```

编译产物为 `artifacts\release\HSCentric.exe` 和 `artifacts\release\HSCentric.Probe.dll`。浏览器测试需要本机 Edge 与 Playwright，常规网页验证见 [WEBUI.md](WEBUI.md)。自动化测试使用本机临时配置、模拟游戏事件和安全模式后端。实机仍需核对当前客户端版本、BepInEx 插件加载顺序、登录失败回调和真实结算通知。
