# P.E.A.K_Graffiti

适用于 Windows 版 PEAK 和 BepInEx 5。喷漆仅在本机显示，联机时队友看不到，也不会上传素材。每次最多保留 12 张，超出后移除最早的一张。喷漆跟随命中的碰撞体，切换场景时随物体销毁。

## 使用

1. 从 Thunderstore 中安装了本模组的配置启动 PEAK。进入可操作角色的场景后，长按 **G** 约 0.25 秒。
2. 在原版表情轮盘最后一格点击 **+**。把素材复制到打开的文件夹，回到游戏重新长按 **G** 刷新。只读取该目录第一层。
3. 先把准星对准 6 米内的岩壁、地面等表面。长按 **G**，将鼠标移到预览上，松开 **G** 或单击左键喷漆。滚轮翻页，每页七个素材位和一个 **+**。
4. 右键、Esc 或移到空白处松开按键可取消。攀爬、死亡或菜单阻止输入时无法打开轮盘。

## 素材

| 格式 | 显示效果 |
| --- | --- |
| PNG | 静态图，支持透明和半透明 |
| APNG（.png 或 .apng） | 推荐用于透明动图，保留半透明边缘和各帧时长 |
| GIF | 支持循环动画和透明色，边缘没有半透明过渡 |
| MP4 | 使用 Unity VideoPlayer 静音循环播放，建议 H.264 短视频，兼容性取决于系统解码器 |

预览和已喷出的图案共享播放进度。图片长边最多输出 1024 像素，长动图会进一步缩小。每个图片文件最多 64 MiB、600 帧，单边最多 8192 像素，总像素最多 16777216。视频不走图片解码器。多个高清视频同时播放可能影响帧率。

## 配置与构建

以下路径相对于当前配置的 `BepInEx` 目录。本地开发构建默认安装到 `%APPDATA%\Thunderstore Mod Manager\DataFolder\PEAK\profiles\project4\BepInEx`。

- 素材目录为 `config\P.E.A.K_Graffiti`。
- 首次加载生成 `config\ruangfafa.peakgraffiti.cfg`。退出游戏后修改并重启生效。`[Input]` 下的 `Key` 使用 Unity KeyCode 名称，如 `G`、`H` 或 `F6`。`HoldSeconds` 控制长按时长。`[Spray]` 下的 `Size` 和 `Distance` 控制长边和射程，单位为米。
- Debug 和 Release 构建都会复制 `ruangfafa.peakgraffiti.dll` 到 `plugins`。构建时引用本机游戏和 BepInEx 程序集，默认游戏目录为 `D:\SteamLibrary\steamapps\common\PEAK`。可在本地 `Config.Build.user.props` 的 MSBuild PropertyGroup 中设置 `PEAKGameRootDir`、`PEAKBepInExDir`、`DeployModFiles`。

```powershell
dotnet build -c Release
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\Test-Frames.ps1
```

Release 构建会自动生成 Thunderstore ZIP，输出到 `artifacts\thunderstore\release\`。追加 `-p:DeployModFiles=false` 可跳过本地安装，追加 `-p:RunThunderPipePackAfterBuild=false` 可跳过打包。构建不会上传文件。

测试检查解码帧数、时长、方向和透明度。游戏内需另行验证轮盘翻页、原版表情切换、MP4 播放和不同表面的贴合情况。
