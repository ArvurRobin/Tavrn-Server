using Microsoft.Extensions.DependencyInjection;
using Tavrn.Hosting.Security;
using Tavrn.Node.Accounts;
using Tavrn.Node.Administration;
using Tavrn.Node.Chat;
using Tavrn.Node.Exports;
using Tavrn.Node.Files;
using Tavrn.Node.Identity;
using Tavrn.Node.Legal;
using Tavrn.Node.Login;
using Tavrn.Node.Mail;
using Tavrn.Node.Personal;
using Tavrn.Node.Profiles;
using Tavrn.Node.Reports;
using Tavrn.Node.Reset;
using Tavrn.Node.Servers;
using Tavrn.Node.Servers.Access;
using Tavrn.Node.Setup;
using Tavrn.Node.SignUp;
using Tavrn.Node.Web;

namespace Tavrn.Node;

/// <summary>Names the parts of the Node that exist once and use each other.</summary>
internal static class NodeServices
{
    public static void AddNodeParts(this IServiceCollection services)
    {
        AddAccounts(services);
        AddServers(services);
        AddAdministration(services);
        AddAccess(services);
    }

    /// <summary>Accounts, and how people get one and log in.</summary>
    private static void AddAccounts(IServiceCollection services)
    {
        services.AddSingleton<PasswordHasher>();
        services.AddSingleton<IAccounts, AccountService>();
        services.AddSingleton<NodeMail>();
        services.AddSingleton<InactiveAccounts>();
        services.AddHostedService<ExpiredEntryCleaner>();
        services.AddSingleton<SignUpPolicy>();
        services.AddSingleton<AuthenticatorTicket>();
        services.AddSingleton<NodeSignUp>();
        services.AddSingleton<SecondFactor>();
        services.AddSingleton<Sessions>();
        services.AddSingleton<NodeLogin>();
        services.AddSingleton<OwnAccount>();
        services.AddSingleton<OwnEmail>();
        services.AddSingleton<LoginReset>();
        services.AddSingleton<ExportSlots>();
        services.AddSingleton<ExportArchive>();
        services.AddSingleton<AccountExport>();
        services.AddSingleton<ServerExport>();
    }

    /// <summary>The Servers and everything that happens on them.</summary>
    private static void AddServers(IServiceCollection services)
    {
        services.AddSingleton<Permissions>();
        services.AddSingleton<MessageLimits>();
        services.AddSingleton<SlowMode>();
        services.AddSingleton<ServerServices>();
        services.AddSingleton<ServerRequests>();
        services.AddHostedService<MessageRemover>();
        services.AddHostedService<ScheduledSender>();
        services.AddSingleton<ContentFolder>();
        services.AddSingleton<RunningUploads>();
        services.AddSingleton<UploadReceiver>();
        services.AddSingleton<FileDownloads>();
        services.AddSingleton<ProfilePictures>();
        services.AddHostedService<FileCleaner>();
        services.AddSingleton<PublicReports>();
    }

    /// <summary>What Node Admins can do.</summary>
    private static void AddAdministration(IServiceCollection services)
    {
        services.AddSingleton<AccountAdministration>();
        services.AddSingleton<AccountCare>();
        services.AddSingleton<PersonalLinks>();
        services.AddSingleton<MailAdministration>();
        services.AddSingleton<NodeAdministration>();
        services.AddSingleton<ServerAdministration>();
        services.AddSingleton<ServerSupervision>();
        services.AddSingleton<ReportAdministration>();
        services.AddSingleton<AccountDataAdministration>();
        services.AddSingleton<BackupAdministration>();
        services.AddSingleton<UpdateAdministration>();
    }

    /// <summary>Who reaches the Node at all, and what strangers see of it.</summary>
    private static void AddAccess(IServiceCollection services)
    {
        services.AddSingleton<ApiGate>();
        services.AddSingleton<ConnectionRule>();
        services.AddSingleton<NodeCertificate>();
        services.AddSingleton<LegalPage>();
        services.AddSingleton<SetupInvitation>();
        services.AddSingleton<NodeSetup>();
    }
}
