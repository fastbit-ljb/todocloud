# TodoCloud Windows 收件匣

这是与 Android 共用云端账号和收件匣的 Windows 桌面客户端。第一版仅提供邮箱密码登录、查看/搜索收件匣、快速添加、修改想法正文、删除和手动刷新。手机端设置的持续时间、开始/截止时间及子项在电脑端可查看；修改正文不会覆盖这些字段。电脑版暂不提供任务、日历和 AI 计划。

客户端默认连接 `https://jiabocloud.xyz/api/v1/`，使用系统证书验证 HTTPS。收件匣的改动直接同步到云端。

## 保持登录

第一次登录后，直接关闭窗口即可。下次使用同一 Windows 用户打开应用时会自动恢复登录并同步收件匣。临时断网时会保留登录状态，联网后点“刷新”即可。再次双击程序会唤起已有窗口，避免两个窗口同时续期。

客户端用 Windows 数据保护 API（DPAPI，当前用户范围）加密保存邮箱和登录令牌，文件位于 `%LOCALAPPDATA%\TodoCloud\session.dat`。密码不会写入磁盘。令牌续期成功后会自动更新此文件。若云端登录已失效，请重新登录。

在共用电脑上离开前，请点击“退出登录”。应用会先清除本机登录信息，再向云端请求撤销刷新令牌。

## 开发运行

使用 Windows 和 .NET 10 SDK 运行客户端。

```powershell
dotnet run --project desktop/TodoCloud.Desktop/TodoCloud.Desktop.csproj
```

以下冒烟测试使用模拟账号和独立临时目录，覆盖登录恢复、令牌续期、收件匣操作及退出登录。

```powershell
dotnet run --project desktop/TodoCloud.Desktop.SmokeTests/TodoCloud.Desktop.SmokeTests.csproj
```

## 发布本机可运行版本

```powershell
dotnet publish desktop/TodoCloud.Desktop/TodoCloud.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

发布文件位于 `desktop/TodoCloud.Desktop/bin/Release/net10.0-windows/win-x64/publish/`。这是供 Windows 电脑直接运行的版本，不会改动手机应用或服务器。
