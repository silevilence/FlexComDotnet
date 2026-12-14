## 从旧 MSIX 迁移

1. 可以在旧版检查更新并安装 [V1.10.0 过渡版](https://github.com/silevilence/FlexComDotnet/releases/tag/V1.10.0)，再检查更新并选择“迁移到 Setup.exe”。也可跳过过渡版，直接下载当前发布的 `_Setup.exe`。
2. 保存工作并关闭旧版。运行 Setup，安装后从开始菜单启动新版，选择“是”备份并导入。如果旧版曾使用 `--data-directory`，直接安装时请运行 `FlexComDotnet_版本号_Setup.exe /MIGRATEFROM="D:\旧数据"`，将路径换成实际目录。
3. 核对设置、快捷指令、脚本和日志后，再卸载当前用户的旧 MSIX。不确定时选择“否”，稍后在 Windows 设置中卸载旧版。请勿先卸载旧版，以免 Windows 清除包内数据。

新版安装数据默认位于 `%LOCALAPPDATA%\FlexComDotnet\Installed`，也可用 `--data-directory "D:\新数据"` 指定。原件备份位于 `%LOCALAPPDATA%\FlexComDotnet\MigrationBackups`。同名文件内容不同时保留两份，沿用目标设置，旧配置另存为 `config.msix-数字.json`。快捷指令和脚本会合并。

如果旧版启动时提示无法写入 WindowsApps 下的 `scripts` 目录，请直接使用 Setup。若旧版进程没有正常退出，请保存其他工作，重启 Windows 后只启动新版。

取消或导入失败后，关闭占用数据库的程序并重新启动新版。也可以在安装目录运行 `FlexComDotnet.exe --migrate-from "D:\旧数据"` 再次导入。便携版继续下载 ZIP。
