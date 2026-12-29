using Dalamud.Configuration;

namespace FF14GamepadHelper;

/// <summary>
/// 插件的用户配置（Dalamud 持久化部分）。
/// <para>
/// 数据字段、默认值和校验都在 <c>Configuration.Model.cs</c> 的同一个 partial 类里；
/// 这里只保留依赖 Dalamud 的 <see cref="IPluginConfiguration"/> 接口和 <see cref="Save"/>，
/// 这样纯逻辑文件也能被测试项目直接编译。
/// </para>
/// </summary>
public sealed partial class Configuration : IPluginConfiguration
{
    /// <summary>
    /// 把当前配置写入 Dalamud 的配置文件（%APPDATA%\XIVLauncherCN\pluginConfigs\FF14GamepadHelper.json）。
    /// 修改配置后调用它，重启游戏后仍然生效。
    /// </summary>
    public void Save()
    {
        Plugin.PluginInterface.SavePluginConfig(this);
    }
}
