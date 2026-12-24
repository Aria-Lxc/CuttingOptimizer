# CuttingOptimizer · 型材下料优化

**1.6.5　|　Windows x64　|　.NET 10 · WPF　|　源码发布**

输入母料规格、锯缝和成品清单，对比不同切法，导出 Word 下料单。独立运行，无需 AutoCAD，生成 Word 文档无需安装 Office。

[使用说明](QUICKSTART.txt) · [业务规则](REQUIREMENTS.md) · [算法与校验](ALGORITHM.md) · [第三方组件](THIRD_PARTY.md)

## 用一组数字检查锯缝设置

母料 6000 mm，成品 1998 mm × 3，锯缝 3 mm。仅件间扣缝时需要 5994 + 6 = 6000 mm，一根刚好。每件扣一次时需要 6003 mm，必须分到两根。录入前先确认现场工艺。

- 每次计算一种材料，支持多种母料定尺和 0.1 mm 精度。
- 先比较母料总长，再比较根数。在相同条件下可对照「切法最少」和「余料最集中」。
- 支持历史回看、合并导出 Word 和四种主题。历史留在本机，请勿提交订单数据。
- 结果需复核。限时或手动停止时，已通过数量与长度校验的方案可能仍未证明最优。

## 从源码构建

本次只发布源码。完整运行包中第三方原生组件的分发核查尚未完成。适用于开发与评估，投产前请自行验证。

1. 使用 Windows x64、PowerShell 7、.NET SDK 10.0.404 和 VC++ v14 x64 运行库。
2. 在项目根目录执行下方第一条命令，从 NuGet 获取十个固定版本包。离线时可按 [清单](dependencies.sha256) 将对应文件预置于 .local/feed。
3. 从[依赖说明](THIRD_PARTY.md)所列的 PackingSolver Windows 包中提取 packingsolver_onedimensional.exe，放到 .local/engine。上游 latest 内容会变，只有匹配清单的快照才能构建。若摘要不同，请获取对应历史包，保留校验。缺少该文件时仍可阅读源码和规则。
4. 执行后两条命令编译并运行核心测试。非默认 SDK 路径可在构建命令后加 -Sdk 指向 dotnet.exe。

```powershell
./scripts/Get-Packages.ps1
./scripts/Build-Stage0.ps1
./tests/CuttingOptimizer.Core.Tests/bin/Release/net10.0-windows/win-x64/CuttingOptimizer.Core.Tests.exe
```

构建产物目录记录在 artifacts/current.txt，保留整个目录，启动 CuttingOptimizer.Desktop.exe。源码快照不含开发机缓存、真实订单和第三方求解器二进制。
