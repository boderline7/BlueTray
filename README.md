# 蓝牙托盘助手（BlueTray）

Windows 托盘常驻的蓝牙小工具：托盘图标直接显示设备电量、一键开关系统蓝牙、按星期定时开关。

## 功能

- **托盘显示电量**：单台设备显示大号数字；两台设备时按设定间隔轮播（置顶设备那一帧带小星标）。
- **三种状态可区分**：蓝牙关闭显示「关」，蓝牙开启但没有设备显示「—」，有设备显示电量数字。
- **左键面板**：列出设备电量与连接状态，可连接、断开、设为托盘设备、设置别名、取消配对。
- **系统级蓝牙开关**：调用系统无线电接口，效果等同「设置 - 蓝牙」里的开关，无需管理员权限。
- **定时开关**：按星期与时间执行，支持休眠唤醒后补执行当天最近一条错过的规则。
- **通知**：低电量、连接、断开、定时执行结果。
- **开机自启**：写入 HKCU Run，路径变化时自动修正。
- **干净落地**：说明文档与默认配置内置于 exe，安装目录只有 `BlueTray.exe`。

## 电量来源（按优先级）

1. 系统 AEP 属性 `System.Devices.BatteryLife` —— 被动读取，不产生蓝牙通信。
2. 经典音频设备 HFP 电量 PnP 属性（`{104EA319-...}`）。
3. BLE 设备订阅 GATT Battery Service（`0x180F` / `0x2A19`）的通知，设备电量变化时才上报；不支持通知的设备才退化为低频读取。

## 运行要求

- Windows 10 2004+ / Windows 11
- 运行已发布的单文件 exe 无需安装 .NET；自行构建需要 .NET 8 SDK

## 构建

```bash
dotnet publish BlueTray/BlueTray.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
  -o BlueTray-win64
```

## 数据位置

- 配置：`%AppData%\BlueTray\config.json`（唯一持久文件，删除即恢复默认）
- 日志：`%AppData%\BlueTray\app.log`（单文件，超过 2MB 自动滚动）

## 目录结构

```
BlueTray/            源码（.NET 8 WinForms）
  Models/            配置与设备快照
  Services/          电量、蓝牙开关、定时、自启、日志、断连
  UI/                托盘图标渲染、面板、设置窗体
  assets/            图标
  使用说明.md        内置到 exe 的用户手册
docs/设计文档.md      方案与实现要点
```
