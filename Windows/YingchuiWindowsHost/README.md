# 鹰锤互联 Windows 主机

在 Windows 当前桌面上运行，iPad 的鹰锤互联通过局域网发现并控制电脑。使用独立 Windows 主机协议适配，不要求启用 Windows 系统远程桌面。

支持发现、六位码配对、保存信任、TLS 1.3 控制、加密 UDP H.264 视频、独立光标、点按、滚动、惯性、拖拽、中文文字输入、常用快捷键及文字剪贴板。连接中断时释放鼠标按键；托盘退出停止监听和服务广播。控制会话同时只允许一台设备。

当前版本使用 Schannel TLS 1.3，在 Windows 11 上验证。Windows Server 2022 或更新系统未实测；Windows 10 不在本版已支持范围内。普通权限下不能保证控制管理员窗口、UAC 安全桌面或登录界面。

本机默认使用 2224×1668 的 iPad 原生虚拟屏。进入原生屏时，自动把物理屏上的应用窗口移入；可最大化的窗口铺满，固定大小的窗口及对话框保持其大小。新打开的应用窗口也会自动归拢，不需要逐个选择。

在“更多 → 显示器”切回显示器 1 / 2 / 3 或“全部屏幕”时，窗口自动恢复原屏幕、位置、大小及窗口状态。停止回传或连接持续中断五秒后恢复，五秒内重连保留布局；退出主机时立即恢复。原位置在移动前通过当前用户的 DPAPI 加密存盘，主机异常退出后的下次启动先尝试恢复，关闭的窗口不会被重新启动。

“更多 → 显示器”另可查看三个物理显示器或全部屏幕总览。单屏和三屏总览均已通过本机真实 GPU 采集、NVIDIA 硬件编码检查；总览按 Windows 实际屏幕摆放位置合成，仅传送一条视频流。点按与独立光标使用对应显示区域的坐标。

三屏总览目前要求各屏处于同一显卡且无旋转；不满足时明确报错，可改选单屏。物理屏的原始宽高比与 iPad 不同时，完整显示会留边；无黑边的日常操作使用原生屏。原生屏此前已获用户确认“已满屏，点按准确”；真实主机窗口的移入、原布局恢复及加密记录重新加载检查已通过，自动整批归拢与恢复尚待最终真机确认。未实现 Windows 系统声音、USB 或广域网中继。

## 运行

运行发布目录中的 `YingchuiWindowsHost.exe`，保持电脑和 iPad 在同一局域网。在 iPad 选择带 PC 图标的 Windows 主机，输入电脑窗口中的当前六位码。以后自动验证已保存的证书和令牌。防火墙阻断时需要允许该程序在当前可信局域网接收入站连接。

窗口关闭后保留托盘，托盘“退出”结束程序。“撤销配对”移除全部可信设备并断开现有连接。配对码每四分钟更新，只用于首次配对，不作为日常连接口令。

实际配置保存在发布目录的 `host.ini`，首次运行由模板生成，不读取环境变量。身份和令牌写入同目录 `identity.dat`，使用当前 Windows 用户的 DPAPI 加密；不要将实际配置、身份或日志打进分发包。

`[video] display=primary` 默认打开物理主屏；`display=native` 默认打开本程序创建的 `ROOT\YINGCHUIVDD` 显示设备。iPad 的显示器选择优先于此默认值，所选屏幕断开时明确报错。此配置不安装驱动，不改变 Windows 的分辨率或显示拓扑。

## 构建

使用 .NET 10 SDK 和 Visual Studio C++ 工具链。`Native/build.cmd` 中的工具链路径与本机安装对应，可按实际安装位置修改。

```powershell
pwsh -File build.ps1
```

发布目录自带 .NET 运行时。`--capture-probe` 仅执行真实桌面采集及 H.264 首帧检查，结果写入 `capture-probe.json`，不生成测试画面。`--display-probe` 只读枚举活动显示屏，将设备标识、位置和实际像素尺寸写入 `display-probe.json`。

`--multidisplay-probe` 依次检查所有实际显示目标的采集、编码和首帧参数，写入各目标的 `capture-*.json` 和总表 `multidisplay-probe.json`。此命令不注入输入，不创建测试桌面内容。

## 采集及编码来源

`Native/WindowsStream` 保存本轮验证过的 WindowsStream 采集、GPU 转换及 Media Foundation 编码模块快照；原 WindowsStream 项目保持不变。文件来源哈希见该目录的 `source-manifest.json`。鹰锤互联自己的线程、队列上限、协议、加密、配对、输入及生命周期代码位于此工程的其他模块。

设计参考：[Microsoft Windows App 输入方式](https://learn.microsoft.com/en-us/windows-app/input-keyboard-mouse-touch-pen)、[Sunshine](https://github.com/LizardByte/Sunshine)、[Moonlight iOS](https://github.com/moonlight-stream/moonlight-ios)。参考硬件编解码、限制排队和客户端交互思路，未引入这些项目的协议实现或源码。
