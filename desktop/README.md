# TodoCloud Windows 收件匣

这是与 Android 共用云端账号和收件匣的 Windows 桌面客户端。第一版仅提供邮箱密码登录、查看/搜索收件匣、快速添加、修改想法正文、删除和手动刷新。手机端设置的持续时间、开始/截止时间及子项在电脑端可查看；修改正文不会覆盖这些字段。电脑版暂不提供任务、日历和 AI 计划。

客户端默认连接 `https://jiabocloud.xyz/api/v1/`，使用系统证书验证 HTTPS。密码和登录令牌仅保存在程序内存里，关闭后需要重新登录。退出登录会清除本机登录信息，并向云端请求撤销刷新令牌。收件匣的改动直接同步到云端。

## 开发运行

需要 Windows 和 .NET 10 SDK：

```powershell
dotnet run --project desktop/TodoCloud.Desktop/TodoCloud.Desktop.csproj
```

不需要真实账号的接口冒烟测试：

```powershell
dotnet run --project desktop/TodoCloud.Desktop.SmokeTests/TodoCloud.Desktop.SmokeTests.csproj
```

## 发布本机可运行版本

```powershell
dotnet publish desktop/TodoCloud.Desktop/TodoCloud.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

发布文件位于 `desktop/TodoCloud.Desktop/bin/Release/net10.0-windows/win-x64/publish/`。这是供 Windows 电脑直接运行的版本，不会改动手机应用或服务器。
