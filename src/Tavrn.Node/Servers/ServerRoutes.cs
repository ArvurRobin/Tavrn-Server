using System.Collections.Frozen;
using Tavrn.Node.Chat;
using Tavrn.Node.Events;
using Tavrn.Node.Files;
using Tavrn.Node.Personal;
using Tavrn.Node.Profiles;
using Tavrn.Node.Reports;
using Tavrn.Node.Repositories;
using Tavrn.Protocol;
using Tavrn.Protocol.Messages;
using Content = Tavrn.Protocol.Messages.Request.ContentOneofCase;

namespace Tavrn.Node.Servers;

/// <summary>The list of everything that members can ask for, and who answers it.</summary>
internal static class ServerRoutes
{
    private static readonly FrozenDictionary<Content, ServerRoute> s_routes = new[]
    {
        CreateServerRoutes(),
        CreateJoiningRoutes(),
        CreateChannelRoutes(),
        CreateRoleRoutes(),
        CreateMemberRoutes(),
        CreateMessageRoutes(),
        CreateThreadRoutes(),
        CreateStatusRoutes(),
        CreatePersonalRoutes(),
        CreateReportRoutes(),
        CreateFileRoutes(),
    }
    .SelectMany(routes => routes)
    .ToFrozenDictionary();

    /// <summary>Returns how a request is answered, or nothing if it is not one for members.</summary>
    public static ServerRoute? Find(Content content)
    {
        return s_routes.GetValueOrDefault(content);
    }

    private static Dictionary<Content, ServerRoute> CreateServerRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            // These also work while the Server is suspended.
            [Content.LoadServer] = ServerRoute.Read((context, _) => ServerActions.Load(context), worksSuspended: true),
            [Content.LeaveServer] =
                ServerRoute.Change(
                    (context, request) => Joining.Leave(context, request.LeaveServer),
                    worksSuspended: true),
            [Content.DeleteServer] =
                ServerRoute.Change((context, _) => ServerActions.Delete(context), worksSuspended: true),
            [Content.RestoreServer] =
                ServerRoute.Change(
                    (context, _) => ServerActions.Restore(context),
                    worksSuspended: true,
                    worksDeleted: true),

            [Content.ChangeServer] =
                ServerRoute.Change((context, request) => ServerActions.Change(context, request.ChangeServer)),
            [Content.SetServerIcon] =
                ServerRoute.Change((context, request) => ServerActions.SetIcon(context, request.SetServerIcon)),
            [Content.HandOverServer] =
                ServerRoute.Change((context, request) => ServerActions.HandOver(context, request.HandOverServer)),
            [Content.ReadSettings] = ServerRoute.Read((context, _) => ServerActions.ReadSettings(context)),
            [Content.ChangeSetting] =
                ServerRoute.Change((context, request) => ServerActions.ChangeSetting(context, request.ChangeSetting)),
            [Content.ReadActionLog] =
                ServerRoute.Read((context, request) => ServerActions.ReadLog(context, request.ReadActionLog)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateJoiningRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.CreateInvite] = ServerRoute.Change(CreateInvite, answersRepeats: true),
            [Content.ListInvites] = ServerRoute.Read((context, _) => InviteActions.List(context)),
            [Content.CancelInvite] =
                ServerRoute.Change((context, request) => InviteActions.Cancel(context, request.CancelInvite)),
            [Content.ListApplications] = ServerRoute.Read((context, _) => ApplicationActions.List(context)),
            [Content.AnswerApplication] =
                ServerRoute.Change((context, request) => ApplicationActions.Answer(context, request.AnswerApplication)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateChannelRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.CreateChannel] =
                ServerRoute.Change((context, request) => ChannelActions.Create(context, request.CreateChannel)),
            [Content.ChangeChannel] =
                ServerRoute.Change((context, request) => ChannelActions.Change(context, request.ChangeChannel)),
            [Content.DeleteChannel] =
                ServerRoute.Change((context, request) => ChannelActions.Delete(context, request.DeleteChannel)),
            [Content.CreateCategory] =
                ServerRoute.Change((context, request) => CategoryActions.Create(context, request.CreateCategory)),
            [Content.ChangeCategory] =
                ServerRoute.Change((context, request) => CategoryActions.Change(context, request.ChangeCategory)),
            [Content.DeleteCategory] =
                ServerRoute.Change((context, request) => CategoryActions.Delete(context, request.DeleteCategory)),
            [Content.ListChannelRules] =
                ServerRoute.Read((context, request) => RuleActions.List(context, request.ListChannelRules)),
            [Content.SetChannelRule] =
                ServerRoute.Change((context, request) => RuleActions.Set(context, request.SetChannelRule)),
            [Content.ListCategoryRules] =
                ServerRoute.Read((context, request) => RuleActions.List(context, request.ListCategoryRules)),
            [Content.SetCategoryRule] =
                ServerRoute.Change((context, request) => RuleActions.Set(context, request.SetCategoryRule)),
            [Content.SetChannelThumbnail] =
                ServerRoute.Change(
                    (context, request) => ChannelActions.SetThumbnail(context, request.SetChannelThumbnail)),
            [Content.SetForumTags] =
                ServerRoute.Change((context, request) => ForumTagActions.Set(context, request.SetForumTags)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateRoleRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.CreateRole] =
                ServerRoute.Change((context, request) => RoleActions.Create(context, request.CreateRole)),
            [Content.ChangeRole] =
                ServerRoute.Change((context, request) => RoleActions.Change(context, request.ChangeRole)),
            [Content.DeleteRole] =
                ServerRoute.Change((context, request) => RoleActions.Delete(context, request.DeleteRole)),
            [Content.CreateGroup] =
                ServerRoute.Change((context, request) => RoleActions.CreateGroup(context, request.CreateGroup)),
            [Content.ChangeGroup] =
                ServerRoute.Change((context, request) => RoleActions.ChangeGroup(context, request.ChangeGroup)),
            [Content.DeleteGroup] =
                ServerRoute.Change((context, request) => RoleActions.DeleteGroup(context, request.DeleteGroup)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateMemberRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.ListMembers] =
                ServerRoute.Read((context, request) => MemberActions.List(context, request.ListMembers)),
            [Content.LoadProfile] =
                ServerRoute.Read((context, request) => ProfileActions.Load(context, request.LoadProfile)),
            [Content.SetMemberRole] =
                ServerRoute.Change((context, request) => MemberActions.SetRole(context, request.SetMemberRole)),
            [Content.SetGroupMember] =
                ServerRoute.Change((context, request) => MemberActions.SetGroup(context, request.SetGroupMember)),
            [Content.RemoveMember] =
                ServerRoute.Change((context, request) => MemberActions.Remove(context, request.RemoveMember)),
            [Content.TimeOutMember] =
                ServerRoute.Change((context, request) => MemberActions.TimeOut(context, request.TimeOutMember)),
            [Content.BanMember] =
                ServerRoute.Change((context, request) => MemberActions.Ban(context, request.BanMember)),
            [Content.LiftBan] =
                ServerRoute.Change((context, request) => MemberActions.LiftBan(context, request.LiftBan)),
            [Content.ListBans] = ServerRoute.Read((context, _) => MemberActions.ListBans(context)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateMessageRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.SendMessage] =
                ServerRoute.Change((context, request) => MessageActions.Send(context, request.SendMessage)),
            [Content.EditMessage] =
                ServerRoute.Change((context, request) => MessageActions.Edit(context, request.EditMessage)),
            [Content.DeleteMessage] =
                ServerRoute.Change((context, request) => MessageActions.Delete(context, request.DeleteMessage)),
            [Content.LoadMessages] =
                ServerRoute.Read((context, request) => MessageActions.Load(context, request.LoadMessages)),
            [Content.SearchMessages] =
                ServerRoute.Read((context, request) => SearchActions.Search(context, request.SearchMessages)),
            [Content.PinMessage] =
                ServerRoute.Change((context, request) => MessageActions.Pin(context, request.PinMessage)),
            [Content.LoadPins] =
                ServerRoute.Read((context, request) => MessageActions.LoadPins(context, request.LoadPins)),
            [Content.React] = ServerRoute.Change((context, request) => ReactionActions.React(context, request.React)),
            [Content.ListReactions] =
                ServerRoute.Read((context, request) => ReactionActions.List(context, request.ListReactions)),
            [Content.Vote] = ServerRoute.Change((context, request) => PollActions.Vote(context, request.Vote)),
            [Content.ClosePoll] =
                ServerRoute.Change((context, request) => PollActions.Close(context, request.ClosePoll)),
            [Content.ListVoters] =
                ServerRoute.Read((context, request) => PollActions.ListVoters(context, request.ListVoters)),
            [Content.ForwardMessage] =
                ServerRoute.Change((context, request) => ForwardActions.Forward(context, request.ForwardMessage)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateThreadRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.RenameThread] =
                ServerRoute.Change((context, request) => ThreadActions.Rename(context, request.RenameThread)),
            [Content.DeleteThread] =
                ServerRoute.Change((context, request) => ThreadActions.Delete(context, request.DeleteThread)),
            [Content.CreatePost] =
                ServerRoute.Change((context, request) => PostActions.Create(context, request.CreatePost)),
            [Content.SetPostTags] =
                ServerRoute.Change((context, request) => PostActions.SetTags(context, request.SetPostTags)),
            [Content.PinPost] =
                ServerRoute.Change((context, request) => PostActions.Pin(context, request.PinPost)),
            [Content.ClosePost] =
                ServerRoute.Change((context, request) => PostActions.Close(context, request.ClosePost)),
            [Content.ListPosts] = ServerRoute.Read((context, request) => PostActions.List(context, request.ListPosts)),
            [Content.LoadPost] = ServerRoute.Read((context, request) => PostActions.Load(context, request.LoadPost)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateStatusRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.ListOnline] = ServerRoute.Read((context, _) => MemberActions.ListOnline(context)),
            [Content.MarkRead] =
                ServerRoute.Repeatable((context, request) => ReadMarkerActions.MarkRead(context, request.MarkRead)),
            [Content.LoadUnread] = ServerRoute.Read((context, _) => ReadMarkerActions.LoadUnread(context)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreatePersonalRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.SetNotifications] =
                ServerRoute.Repeatable(
                    (context, request) => NotificationActions.Set(context, request.SetNotifications)),
            [Content.SaveMessage] =
                ServerRoute.Repeatable((context, request) => SavedActions.Save(context, request.SaveMessage)),
            [Content.ScheduleMessage] =
                ServerRoute.Change((context, request) => ScheduleActions.Add(context, request.ScheduleMessage)),
            [Content.ListScheduledMessages] = ServerRoute.Read((context, _) => ScheduleActions.List(context)),
            [Content.CancelScheduledMessage] =
                ServerRoute.Change(
                    (context, request) => ScheduleActions.Cancel(context, request.CancelScheduledMessage)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateReportRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.Report] = ServerRoute.Change((context, request) => ReportActions.Add(context, request.Report)),
            [Content.ListReports] =
                ServerRoute.Read((context, request) => ReportActions.List(context, request.ListReports)),
            [Content.DecideReport] =
                ServerRoute.Change((context, request) => ReportActions.Decide(context, request.DecideReport)),
        };
    }

    private static Dictionary<Content, ServerRoute> CreateFileRoutes()
    {
        return new Dictionary<Content, ServerRoute>
        {
            [Content.StartUpload] =
                ServerRoute.Change((context, request) => UploadActions.Start(context, request.StartUpload)),
            [Content.CancelUpload] =
                ServerRoute.Change((context, request) => UploadActions.Cancel(context, request.CancelUpload)),
            [Content.AddItem] = ServerRoute.Change((context, request) => ItemActions.Add(context, request.AddItem)),
            [Content.RemoveItem] =
                ServerRoute.Change((context, request) => ItemActions.Remove(context, request.RemoveItem)),
            [Content.ListItems] = ServerRoute.Read((context, request) => ItemActions.List(context, request.ListItems)),
            [Content.HideForeignItem] =
                ServerRoute.Change((context, request) => ItemActions.Hide(context, request.HideForeignItem)),
        };
    }

    /// <summary>The code of a repeated request was never stored, so this has to create another one.</summary>
    private static Reply CreateInvite(ServerContext context, Request request)
    {
        ActionId.TryRead(request.ActionId, out ActionId? action);
        long? repeated = HandledActions.Find(context.Connection, context.Account, action!.Value);
        return InviteActions.Create(context, request.CreateInvite, repeated);
    }
}
