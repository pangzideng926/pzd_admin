# PZD WMS PDA — Capacitor Android 构建与扫码桥接说明

本工程基于 **Capacitor + React 19 + Vite + Tailwind 4** 构建，复用 `../web/src/shared/` 源码级契约、HTTP 拦截器与权限引擎。

## 1. 本地 H5 / 移动视口开发

```powershell
cd pda
npm install
npm run dev
```

- 默认监听 `http://localhost:5174`，代理 `/api` 至后端 `http://localhost:5000`。
- 建议使用浏览器 DevTools 移动设备仿真（`390×844` PDA 竖屏）调试。

## 2. 生成 Capacitor Android 原生工程与 APK

> 前置条件：本机已安装 JDK 17+ 与 Android SDK（Android Studio）。

```powershell
cd pda
npm install
npm run build

# 首次初始化 Android 工程（android/ 已在 .gitignore 中忽略）
npx cap add android

# 每次构建前端 dist 后同步至 Android 工程
npx cap sync android

# 打开 Android Studio 或直接 Gradle 打包
npx cap open android
```

若使用命令行打包 Debug APK：

```powershell
cd pda/android
./gradlew assembleDebug
```

产物位于：`pda/android/app/build/outputs/apk/debug/app-debug.apk`。

## 3. 工业 PDA 扫码头接入（DataWedge / Broadcast / HID）

`pda/src/core/pdaScanner.ts` 同时支持以下三种扫码通道：

1. **HID 键盘楔模式**：硬件扫码头配置为「模拟键盘输出 + 回车后缀（Enter）」，焦点在页面或扫码栏时自动捕获并提交。
2. **Android DataWedge Broadcast Intent 桥接**：
   - 在 Android 原生 `MainActivity` 注册 `BroadcastReceiver` 监听 DataWedge Intent（如 `com.symbol.datawedge.api.RESULT_ACTION`，Extra `com.symbol.datawedge.data_string`）。
   - 收到扫码字符串后通过 `WebView.evaluateJavascript` 调用：
     ```javascript
     window.__pdaTriggerScan && window.__pdaTriggerScan("<SCAN_VALUE>");
     ```
   - 或派发自定义 DOM 事件：
     ```javascript
     window.dispatchEvent(new CustomEvent('pda-scan', { detail: '<SCAN_VALUE>' }));
     ```
3. **触屏手动输入**：支持在扫码框内手动键入编码后点击「扫码」或按回车。

## 4. 服务端地址配置（真机打包）

开发期通过 Vite `/api` 代理转发至 `http://localhost:5000`。真机 APK 部署至局域网时，可在构建前设置环境变量 `VITE_API_BASE_URL`（如 `http://192.168.1.100:5000/api/v1`）或在 `pda/capacitor.config.ts` 配合内网网关地址。
