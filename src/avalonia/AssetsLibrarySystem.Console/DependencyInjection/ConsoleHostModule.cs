using AssetsLibrarySystem.Application.Infrastructure;
using AssetsLibrarySystem.ConsoleHost.AgentTools;
using Autofac;

namespace AssetsLibrarySystem.ConsoleHost.DependencyInjection;

public sealed class ConsoleHostModule : Module
{
    protected override void Load(ContainerBuilder builder)
    {
        // 与 Avalonia 共用 data/user-settings.json 的模型配置（设置页可改、持久化），
        // 避免 Console 沿用 appsettings 默认值与 UI 实际使用的 embedding 模型不一致。
        builder.RegisterType<UserSettingsModelOptionsProvider>()
            .As<ISearchModelOptionsProvider>()
            .SingleInstance();

        builder.RegisterType<ConsoleCommandRunner>()
            .AsSelf()
            .SingleInstance();

        builder.RegisterType<AgentToolInvoker>()
            .AsSelf()
            .SingleInstance();

        builder.RegisterType<ClipExtractionService>()
            .AsSelf()
            .SingleInstance();

        builder.RegisterType<AgentDiagnosticsService>()
            .AsSelf()
            .SingleInstance();

        builder.RegisterType<AgentConfigurationService>()
            .AsSelf()
            .SingleInstance();
    }
}
