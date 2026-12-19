# PowerTrace 1.0.0-preview.2

Windows 11 x64 便携预览版。基于 87feef3 的本地修改，采用 WPF 实现 Fluent 浅色风格。
完整解压后启动 PowerTrace.exe。先从托盘退出旧版，两个版本共用同一用户的本地数据库和首选项。启动会执行正常到期清理并将未正常结束的历史会话标记为中断。关闭主窗口会保留托盘进程。未签名。

## 变更和验证范围

| 编号 | 处理 | 验证 |
|---|---|---|
| PT-01 | 录制时清预览和锁定结果操作，导出捕获已选会话 | 隔离窗口两次手动录制，4 个及 5 个样本。未实写导出 |
| PT-02～04 | 滚动五分钟统计、左边界可信样本、供电事件分隔连续区间 | 合成回放 S1～S6 |
| PT-05～06 | 按偏好渲染状态。读取失败暂停持久化，写临时文件后替换，失败提示保留 | 代码检查，未在真实配置中注入故障 |
| PT-07 | 启动清理，每小时检查 UTC 日期变化，唤醒时补查 | 临时 SQLite 库验证过期清理，未跨日实测 |
| PT-08 | 录制期间锁定持久化选择，退出结算，启动恢复中断会话 | 隔离 SQLite 恢复检查 |
| PT-09 | 异步采集按代次丢弃跨会话结果，补采并标记间隔 | 代码检查，未注入硬件延迟 |
| PT-10 | 10 秒无结果标记过期，独立十分钟截止计时，限制一个在途查询 | 不强杀驱动请求，永久挂起时可能需重启应用 |
| PT-11 | 回滚前重读核对方案和值，恢复后验证 | 模拟失败和并发外部修改。系统接口不支持原子比较写入，仍存在极短竞态 |

概览、诊断、最小化和托盘的计划采样间隔分别为 5、2、15、15 秒。单视觉对象绘制四条趋势，离开概览停止重绘。方向键或悬停查看读数。电池净功率仅代表电池侧。
未完成正式长测、多设备、深色、高 DPI、读屏与实际电源设置写入验收。未引入安装器或额外系统服务。

## 构建与检查

在 Windows 及适用 .NET SDK 下从仓库根目录执行。

```powershell
dotnet run -c Release --project tests/PowerTrace.Replay
dotnet publish tests/PowerTrace.Checks -c Release -r win-x64 --self-contained true -o out/checks
.\out\checks\PowerTrace.Checks.exe
dotnet publish src/PowerTrace -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o out/PowerTrace
.\out\PowerTrace\PowerTrace.exe --smoke
```

Checks 使用独立临时数据目录。添加 --show 可打开三分钟的界面检查窗口，系统设置入口仍连接真实系统，仅查看。
