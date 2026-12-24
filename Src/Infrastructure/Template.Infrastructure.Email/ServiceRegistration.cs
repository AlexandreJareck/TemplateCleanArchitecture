using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Template.Application.Interfaces.Email;

namespace Template.Infrastructure.Email;

public static class ServiceRegistration
{
    /// <summary>
    /// Replaces the default <see cref="IEmailSender"/> with the SMTP adapter. Building the container never contacts the
    /// mail server; with <c>EmailSettings:Enabled</c> false the adapter reports itself as disabled.
    /// </summary>
    public static IServiceCollection AddEmailInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<EmailSettings>, EmailSettingsValidator>();
        services.AddOptions<EmailSettings>().Bind(configuration.GetSection(EmailSettings.SectionName)).ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.Replace(ServiceDescriptor.Singleton<IEmailSender, SmtpEmailSender>());
        services.AddSingleton(provider => EmailSettingsValidator.LinksTo(provider.GetRequiredService<IOptions<EmailSettings>>().Value.ApplicationUrl));
        return services;
    }
}
