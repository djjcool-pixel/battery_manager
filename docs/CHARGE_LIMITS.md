# 硬件充电上限（实验）

在设置中查看「智能充电管理」。软件提醒与固件限充独立，修改提醒不会调用厂商命令。退出 PowerTrace 后固件设置可能仍然生效。

## 支持情况

- 其他神舟 / 蓝天平台提供 BIOS 查找指引。部分机型有 Advanced → Advanced Chipset Control → FlexiCharger，菜单和起止范围取决于实际固件。没有已验证的 Windows 读写接口时，不能判断是否已开启限充。请勿将省电模式或满电停充当作支持证据。
- Dell 实验适配以 [Dell Command | Configure 4.3 CLI 参考手册第 98 页](https://dl.dell.com/topicspdf/command-configure_Reference-Guide2_en-us.pdf#page=98) 的 PrimaryBattChargeCfg 为准。只检查标准安装目录中的受信任 Dell 签名 X86_64 工具。程序不自动安装工具、不提权、不接收 BIOS 密码。接口、权限或输出格式不符合预期时不提供写入。尚未通过 Dell 真机验收。
- 其他平台暂时使用厂商工具。不直接访问 EC 寄存器，不模拟插拔。

## 神舟 NH5x_NH7xHP

- 已验证 AcpiBridge 1.0.0.7 和 CLV0002 组件 1.0.0.38 的组合。仅匹配 HASEE Computer、NH5x_NH7xHP、BIOS 1.07.06ITHZX1、x64。核对已安装的 AcpiBridge.sys 和系统 DriverStore 中厂商 InsydeDCHU.dll 的 SHA-256。驱动更新后如校验失败需重新验证。无需分发 OEM 文件。
- 本机通过厂商库的整数查询读取到 0x00645F00，对应关闭、保存起充 95%、停充 100%。关闭时不把保存值作为当前生效的限制。该结果不能证明 BIOS 菜单可见或物理充电行为。
- 固件 DSDT 的 CLV0001 分派区分读取和设置，读回依次为状态、起充值、停充值。参考 [TUXEDO 蓝天驱动](https://github.com/tuxedocomputers/tuxedo-drivers/blob/main/src/clevo_keyboard.h) 的旧版 FlexiCharger 和 [ControlHub](https://github.com/riziry/ControlHub/blob/main/Hardware.cs) 的 Windows 厂商库调用。未采用写回原值来探测支持，也未使用其他机型的新版包命令。
- 适配的神舟启动时自动读取一次，也可在设置页重新读取。关闭时编辑框预填 50% / 80%，仅供预览。起充候选 40、50、60、70、80、95，停充候选 60、70、80、90、100，起充值必须更低。候选来自同类平台，未逐项实机验证。本机已实测一次从关闭 95% / 100% 切换到开启 50% / 80%，重复读回一致，随即恢复关闭 95% / 100%，独立进程复核原始值一致。未验证实际充电起停、关机或重启后的保持行为。两阶段写入无法保证原子性，失败时必须重新读取。
- 运行测试程序加 --flex-read 仅执行查询。窗口测试加 --show --notice-test --runtime-demo --narrow --verify-flex-read 会实际读取硬件，其余电池数据为模拟输入。常规测试不会调用固件。

## Dell 验证步骤

1. 选择「读取充电策略」，记下原策略和起止值。无法读取则停止。
2. 开始值 50%–95%，停止值 55%–100%，差值至少 5 个百分点。预览显示旧值和目标值，默认取消。仅在获得设备使用者同意后确认。
3. 先重读原策略，发现变化就停止。提交后重新查询，只有读回一致才显示确认。超时后等待工具退出再核对，切勿反复提交。
4. 「恢复原策略」可恢复首次开启管理前记录的策略。若本地记录丢失，请按先前记下的值在厂商工具中恢复。
5. 读回一致只代表策略已保存。仍需观察正常充电周期的实际起停行为。不得由单次零功率、插电下降或 Windows 到量通知推断限充成功。
