# Third-party notices / 第三方说明

Honor Control is independent of HONOR. Product and game names identify compatibility only.

| Component | License / source |
| --- | --- |
| .NET runtime and libraries | MIT and included third-party notices · https://github.com/dotnet/runtime |
| Windows App SDK / WinUI | MIT and component notices · https://github.com/microsoft/WindowsAppSDK |
| System.Management / System.Drawing.Common | .NET package license and notices · https://github.com/dotnet/runtime |

Runtime dependencies keep their own licenses. The project's noncommercial terms do not restrict independent rights granted by those dependencies. Build outputs include their original runtime notice files; do not remove them when redistributing.

Hardware APIs are called through the user's installed Windows, Intel, NVIDIA and audio drivers. These drivers, HONOR Histen calibration, Fortemedia components, the Realtek Audio Universal Service and OEM executables are not included in this source repository or public release. The only color file shipped is the built-in P3 display profile `BackendSource/MagicP3.icc`, whose copyright tag reads "No copyright, use freely"; it backs up a missing factory P3 ICC and is not panel calibration data. Their vendors' terms continue to apply. RPC and COM interface definitions, executable-name scene classifications and device policy values document observed interoperability on the stated models; they do not grant rights to vendor software.

本项目不分发原厂管家 DLL、驱动、个人日志、注册表备份或内屏 ICC/LUT 校准数据。唯一随包的色彩文件是内置 P3 显示配置文件 `BackendSource/MagicP3.icc`，其版权字段为“No copyright, use freely”，仅在本机缺少原厂 P3 ICC 时作后备，不属于本机校准数据。场景表与固件策略值记录 DRA-XX 与 DRB-P 设备上的兼容行为。第三方组件保持各自许可，项目的非商业条款只适用于作者有权授权的代码和材料。
