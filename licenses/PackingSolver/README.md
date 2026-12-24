# PackingSolver 一维求解程序及其依赖

适用于 CuttingOptimizer 1.6.6 中的 `worker/engine/packingsolver_onedimensional.exe`。该文件来自 [PackingSolver 3c242455](https://github.com/fontanf/packingsolver/tree/3c242455cccd26b905907044b460d2304ca80718) 的 [Windows 发布构建](https://github.com/fontanf/packingsolver/actions/runs/49192463087)，按上游原文件收录。PackingSolver 本体采用 [MIT](PackingSolver-MIT.txt)。

## COIN-OR 源码获取声明

本程序所含的 COIN-OR 受许可代码及其对应源码按适用的 Eclipse Public License 提供。各发行源码根目录附 [EPL 2.0](EPL-2.0.txt)，库子目录另附 [EPL 1.0](EPL-1.0.txt)，两套上游声明均保留。各组件的著作权、专利、免责声明和再分发要求见各自原文。产品自身的条款不限制这些组件的许可权利。

可免费从 [1.6.6 版附件](https://github.com/Aria-Lxc/CuttingOptimizer/releases/tag/v1.6.6) 下载 `CuttingOptimizer-1.6.6-ThirdPartySources.zip`，解压后打开 `Packing-Sources/`。也可直接按下表获取相应上游源码。所附三个源码归档均未改动。

| 库 | 公开源码 | 对应归档 | 上游作者名单 |
|---|---|---|---|
| Clp 1.17.8 | [f4c84302](https://github.com/coin-or/Clp/tree/f4c8430228bddfbe80dd74c7f32898e9dda88b05) | Clp-1.17.8.zip | [AUTHORS](Clp-AUTHORS.txt) |
| CoinUtils 2.11.9 | [385a1302](https://github.com/coin-or/CoinUtils/tree/385a130267220d298f84d76ee0f6bbf20c562f97) | CoinUtils-2.11.9.zip | [AUTHORS](CoinUtils-AUTHORS.txt) |
| Osi 0.108.8 | [24af86fb](https://github.com/coin-or/Osi/tree/24af86fb1d71d33abbf014e193da0001ea08fa08) | Osi-0.108.8.zip | [AUTHORS](Osi-AUTHORS.txt) |

[上游依赖定义](https://github.com/fontanf/packingsolver/blob/3c242455cccd26b905907044b460d2304ca80718/extern/CMakeLists.txt)锁定了 [MathOptSolversCMake 70f93928](https://github.com/fontanf/mathoptsolverscmake/blob/70f93928c176a87f715744965c9d61843d3e9fcc/extern/CMakeLists.txt)。它为 CLP 配置了上表三个 Windows 静态库输入。Osi 一并提供以便复核，构建输入不表示每个可选模块都会进入最终程序。

## 其他随附声明

- [nlohmann/json 3.11.3](https://github.com/nlohmann/json/tree/v3.11.3) 由 [optimizationtools](https://github.com/fontanf/optimizationtools/blob/f42032fe571b9291c0858efed43d205961643366/extern/CMakeLists.txt) 引入。保留 [MIT 原文](nlohmann-json-3.11.3-MIT.txt) 及[作者和内含组件说明](nlohmann-json-3.11.3-notices.txt)，包括 Niels Lohmann、Björn Hoehrmann、Florian Loitsch 和 Hedley 的归属。
- [HiGHS 1.13.1](https://github.com/ERGO-Code/HiGHS/tree/v1.13.1) 采用 [MIT](HiGHS-1.13.1.txt)。[额外声明](HiGHS-1.13.1-NOTICES.txt)及同目录 HiGHS-*.txt 收录 filereaderlp、pdqsort、zstr、AMD、METIS、RCM 和 CLI11 等许可。有些只用于可选功能或独立工具，这里一并保留。CLI11 保留的是上游头文件前 32 行的版权和许可文本。
- Boost 1.84.0 及 Fontan 系列库的许可见随包 licenses 目录中的 boost.txt、fontan-*.txt 和 sources.txt。
- [来源和 SHA-256](Provenance.json) 记录上游 Actions 工件、内部发布包、EXE、三个 Windows 输入及对应源码。历史工件有保存期限，当前 latest 可能已变更。源码随本版独立提供，无需依赖历史工件链接。
