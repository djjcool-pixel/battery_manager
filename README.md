# PowerTrace · 电源哨兵

面向 Windows 11 的电源与电池监测工具，区分外接电源、净充放电和电池健康，用时间线辅助排查插电掉电与供电断续。

**当前阶段为 Beta 1。监测默认只读。电源超时仅在用户预览并确认后修改。** 电池净功率不等于适配器瓦数；设备没上报时不会猜测。支持 50–100% 充电提醒；硬件限充请用厂商认可的设置。

- [Beta 1 功能、限制和隐私说明](docs/BETA_1.md)
- [Beta 2、RC 和 1.0 待开发路线图](ROADMAP.md)
- [产品设计与开发规格](docs/PRODUCT_DESIGN.md)
- [开发、构建、使用和真机验收](docs/DEVELOPMENT.md)
- [Windows 构建及可下载产物](../../actions/workflows/windows.yml)

```powershell
dotnet run --project tests/PowerTrace.Replay -c Release
dotnet run --project src/PowerTrace -c Release
```
