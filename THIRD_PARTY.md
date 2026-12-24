# 运行依赖清单与阶段 7 复核

仅用于本机开发和内部准入，未获准作为工厂生产软件对外分发。哈希见 dependencies.sha256，NuGet 依赖树及 SHA-512 内容标识见项目的 packages.lock.json。所有包仅从 .local/feed 还原。

|组件|来源与版本|许可及处理|
|---|---|---|
|PackingSolver 一维 CLI|[官方 Windows 包](https://github.com/fontanf/packingsolver/releases/download/latest/packingsolver-windows-x64.zip)，R0 保留的快照。ZIP SHA-256 为 D9FCF8FA5AB3FEC0D4FA0FB9D53C24F8FE966EA33CB00D3895B53C599D7F5D41，取其中 packingsolver_onedimensional.exe。|[审查源码 3c242455](https://github.com/fontanf/packingsolver/tree/3c242455cccd26b905907044b460d2304ca80718) MIT，见 licenses/packingsolver.txt。latest 可变，禁止按 URL 自动更新，不能据此认定二进制与审查提交一一对应。|
|Google.OrTools / Google.OrTools.runtime.win-x64|[NuGet 9.15.6755](https://www.nuget.org/packages/Google.OrTools/9.15.6755)，nuspec 提交 551ad10d94835c99e5e1e684500d3db398c0e345|Apache-2.0，licenses/or-tools.txt。另有 linux-arm64、linux-x64、osx-arm64、osx-x64 同版传递依赖，只进入离线源。|
|Google.Protobuf|[NuGet 3.33.1](https://www.nuget.org/packages/Google.Protobuf/3.33.1)，提交 a8d85ffbc7158660b4247f732371d1b07780510e|BSD-3-Clause，licenses/protobuf.txt。|
|.NET 10 SDK / win-x64 运行包|构建 SDK 10.0.404。Microsoft.NETCore.App、Microsoft.WindowsDesktop.App 和 Microsoft.AspNetCore.App 的 Runtime.win-x64 10.0.15，来自本机 NuGet 缓存。|仅前两项随程序发布。运行包 MIT 文本和声明见 licenses/netcore.txt、netcore-notices.txt、windowsdesktop.txt。SDK 不随程序发布。|
|Microsoft VC++ v14 x64|[微软说明](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist)，本机已安装 14.52.37025。|OR-Tools 原生库需要系统提供 MSVCP140.dll、VCRUNTIME140.dll、VCRUNTIME140_1.dll。未复制系统 DLL，未安装、打包或代为接受运行库许可。|

## 使用边界

- 通过控件初始化和固定整数算例，只说明本机可加载及调用。OR-Tools [#5293](https://github.com/google/or-tools/issues/5293)、[#5582](https://github.com/google/or-tools/issues/5582)、[#5787](https://github.com/google/or-tools/issues/5787) 相关的正确性与停止风险仍须独立复核。该版本只准用于测试和生成候选，不能单独认定生产方案全局最优。
- 生产求解使用根数优先的分级成本，只有阶段 0 固定诊断算例保留旧总长成本。分清 Waste 和 FullWaste。比较成本存在容差。任何原生状态均不得跳过独立校验或作为唯一最优证据。
- 发布前核对 PackingSolver 构建来源及其静态链接组件（包括 Boost、HiGHS、Fontan 系列库等），OR-Tools 原生包内的 zlib、bzip2、Abseil、RE2、Protobuf、utf8_validity、HiGHS、SCIP 等实际附带版本、版权及 NOTICE，并核实 VC++ 离线部署许可。不得用顶层项目许可证代替这些审查。
- 本阶段未引入 R0 其他项目的源代码、测试数据、Python 或 Node 运行环境。

## 阶段 7 复核 · 2026-12-14

- 原生路径仍限制在 worker。测试以 SHA-256 比较随包 CLI 和锁定快照，并逐个核对运行包内的 10 个原生 DLL 与 NuGet 归档成员。10 个 NuGet 包已执行离线签名检查，未在线复核吊销状态。依赖完整性不等同于无缺陷或已获外部分发许可。
- [OR-Tools 对应提交的依赖定义](https://github.com/google/or-tools/blob/551ad10d94835c99e5e1e684500d3db398c0e345/cmake/dependencies/CMakeLists.txt)列出 zlib 1.3.1、Abseil 20250814.1、Protobuf 33.1、RE2 2025-08-12、HiGHS 1.12.0、SCIP 10.0.0、SoPlex 8.0.0。随包 zlib1、libprotobuf、highs 的 PE 版本分别为 1.3.1、33.1.0、1.12.0。bz2 的 PE 版本为 1.0.6，构建定义使用浮动分支，许可文本按该文件版本留存。utf8_validity 对照 Protobuf 子目录。不能从版本标签推断完整静态链接关系。
- [PackingSolver 审查提交的构建依赖](https://github.com/fontanf/packingsolver/blob/3c242455cccd26b905907044b460d2304ca80718/extern/CMakeLists.txt)包含 Boost 1.84、HiGHS 1.13.1 和 Fontan 的多个库。已保留对应的许可原文。CLI 在留存 ZIP 中的字节一致，未取得能将该 ZIP 唯一绑定到源码提交及全量静态依赖的构建证明。
- 新增的 19 份上游许可原文、来源与摘要见 [licenses/sources.txt](licenses/sources.txt)。所列还包括可能参与构建的组件，仅供审查。NuGet 的 Windows 原生包未提供完整组件 NOTICE 或构建物料清单。外发前仍需确认完整链接关系、附加声明和授权。
- VC++ 由目标系统提供，不包含微软安装程序或复制的系统 DLL。部署方应核对[微软运行库部署说明](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files?view=msvc-170)。自包含的 .NET 与 VC++ 为不同前置条件。
