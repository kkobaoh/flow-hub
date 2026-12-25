using System.Text.Json;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.Agv;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.Simulator;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト。初期設定（最初の管理者）と、ログインとログアウト。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemLoginTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task 初期設定で認証されていない場合は管理者を作成できない()
    {
        var client = await ServeAsync(await StartAsync());
        using var body = new StringContent("""{"userId":"admin01"}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(new Uri("/identity/setup/administrator", UriKind.Relative), body, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task 初期設定のログインから管理者を作り使用済みのセッションを断る()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        await SeedConsumablesAsync();
        var client = await ServeAsync(await StartAsync(), setupLogin: true);

        var hubUri = new Uri("/hubs/screen/negotiate?negotiateVersion=1", UriKind.Relative);
        using var anonymousHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousHub.StatusCode);
        var statusUri = new Uri("/system/status", UriKind.Relative);
        using var anonymousStatus = await client.GetAsync(statusUri, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStatus.StatusCode);
        using var anonymousStart = await Send("/system/start", "{}", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStart.StatusCode);
        var loginToken = await FormToken("/identity/setup/login-form");
        using var login = await Send("/identity/setup/login", """{"password":"initial-password"}""", loginToken);
        Assert.Equal((HttpStatusCode.OK, "allowed"), await ResultOf(login)); // 成功も断りも 200 と result（2026-12-21）
        using var setupHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Unauthorized, setupHub.StatusCode);
        var form = await FormToken("/identity/setup/form");
        using var forbidden = await Send("/identity/setup/administrator", """{"userId":"first"}""", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);
        using var created = await Send("/identity/setup/administrator", """{"userId":"first"}""", form);
        Assert.Equal((HttpStatusCode.OK, "created"), await ResultOf(created));
        Assert.NotEmpty(JsonNode.Parse(await created.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>());
        Assert.True(created.Headers.CacheControl?.NoStore);
        using var again = await Send("/identity/setup/login", """{"password":"initial-password"}""", await FormToken("/identity/setup/login-form"));
        Assert.Equal((HttpStatusCode.OK, "completed"), await ResultOf(again));
        var temporary = JsonNode.Parse(await created.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        var credentials = new JsonObject { ["userId"] = "first", ["password"] = temporary }.ToJsonString();
        using var firstLogin = await Send("/identity/user/login", credentials, await FormToken("/identity/user/form"));
        Assert.Equal(HttpStatusCode.OK, firstLogin.StatusCode);
        Assert.True(JsonNode.Parse(await firstLogin.Content.ReadAsStringAsync(Token))!["mustChangePassword"]!.GetValue<bool>());
        using var beforeChange = await client.GetAsync(new Uri("/identity/user/account", UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.Forbidden, beforeChange.StatusCode);
        using var temporaryStatus = await client.GetAsync(statusUri, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryStatus.StatusCode);
        using var temporaryHub = await client.PostAsync(hubUri, null, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryHub.StatusCode);
        var rolesPath = new Uri("/identity/user/roles", UriKind.Relative);
        using var temporaryRoles = await client.GetAsync(rolesPath, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryRoles.StatusCode);
        using var changed = await Send("/identity/user/initial-password", """{"password":"permanent-test-password"}""",
            await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var roles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.Equal(4, roles.Count);
        Assert.Equal("admin", Assert.Single(roles, r => r!["fixed"]!.GetValue<bool>())!["id"]!.GetValue<string>());
        var users = JsonNode.Parse(await client.GetStringAsync(new Uri("/identity/user/users", UriKind.Relative), Token))!.AsArray();
        var first = Assert.Single(users)!;
        Assert.Equal("first", first["id"]!.GetValue<string>());
        Assert.Equal("admin", first["role"]!.GetValue<string>());
        Assert.DoesNotContain("passwordHash", first.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        const string addPath = "/identity/user/users";
        var csrf = await FormToken("/identity/user/session");
        const string savePath = "/identity/user/roles/save";
        const string newRole = """{"name":" Ops ","minutes":"480","permissions":["emergencyStop","viewConsumableConfig","arrivalAdd"]}""";
        using var injected = await Send(savePath, """{"name":" Ops ","minutes":"480","permissions":["emergencyStop","userAdmin"]}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, injected.StatusCode);
        using var invalidSave = await Send(savePath, newRole, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidSave.StatusCode);
        using var createdRole = await Send(savePath, newRole, csrf);
        Assert.Equal((HttpStatusCode.OK, "saved"), await ResultOf(createdRole));
        using var duplicateRole = await Send(savePath, newRole, csrf);
        Assert.Equal((HttpStatusCode.OK, "duplicate"), await ResultOf(duplicateRole));
        using var differentCase = await Send(savePath, """{"name":"ops","minutes":"1"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "saved"), await ResultOf(differentCase));
        using var huge = await Send(savePath, """{"name":"long","minutes":"99999999999999999999"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, huge.StatusCode);
        var savedRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var ops = Assert.Single(savedRoles, r => r!["name"]!.GetValue<string>() == "Ops")!;
        Assert.False(ops["isDefault"]!.GetValue<bool>());
        var expectedPermissions = new[] { "arrivalAdd", "emergencyStop", "viewConsumableConfig" };
        Assert.Equal(expectedPermissions, ops["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal));
        var edited = new JsonObject { ["roleId"] = ops["id"]!.GetValue<string>(), ["name"] = "Night", ["minutes"] = "90" };
        using var edit = await Send(savePath, edited.ToJsonString(), csrf);
        Assert.Equal((HttpStatusCode.OK, "saved"), await ResultOf(edit));
        var afterEdit = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.Equal(90, Assert.Single(afterEdit, r => r!["name"]!.GetValue<string>() == "Night")!["idleTimeoutMinutes"]!.GetValue<int>());
        edited["name"] = "Later";
        edited["minutes"] = "60";
        using var laterEdit = await Send(savePath, edited.ToJsonString(), csrf);
        Assert.Equal((HttpStatusCode.OK, "saved"), await ResultOf(laterEdit));
        var latestRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var latest = Assert.Single(latestRoles, r => r!["id"]!.GetValue<string>() == ops["id"]!.GetValue<string>())!;
        Assert.Equal("Later", latest["name"]!.GetValue<string>());
        Assert.Equal(expectedPermissions, latest["permissions"]!.AsArray().Select(p => (string)p!).Order(StringComparer.Ordinal));
        Assert.Equal(60, latest["idleTimeoutMinutes"]!.GetValue<int>());
        using var blankName = await Send(savePath, """{"name":"  ","minutes":"1"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, blankName.StatusCode);
        using var renameAdmin = await Send(savePath, """{"roleId":"admin","name":"changed","minutes":"30"}""", csrf);
        const string permissionsPath = "/identity/user/roles/permissions";
        const string manual = """[{"roleId":"viewer","permission":"manualMove","enabled":true}]""";
        async Task CheckPermissions(string body, HttpStatusCode expected, string requestToken, string? result = null)
        {
            using var response = await Send(permissionsPath, body, requestToken);
            Assert.Equal((expected, result), await ResultOf(response));
        }
        await CheckPermissions(manual, HttpStatusCode.BadRequest, "invalid");
        await CheckPermissions(manual, HttpStatusCode.OK, csrf, "saved");
        const string otherCheck = """[{"roleId":"viewer","permission":"processTypeAdd","enabled":true}]""";
        await CheckPermissions(otherCheck, HttpStatusCode.OK, csrf, "saved");
        await CheckPermissions(manual, HttpStatusCode.OK, csrf, "saved");
        const string undo = """[{"roleId":"viewer","permission":"manualMove","enabled":false}]""";
        await CheckPermissions(undo, HttpStatusCode.OK, csrf, "saved");
        await CheckPermissions("""[{"roleId":"viewer","permission":"processTypeAdd","enabled":false},{"roleId":"gone","permission":"manualMove","enabled":true}]""", HttpStatusCode.OK, csrf, "notFound");
        await CheckPermissions("""[{"roleId":"viewer","permission":"userAdmin","enabled":true}]""", HttpStatusCode.BadRequest, csrf);
        await CheckPermissions("""[{"roleId":"admin","permission":"manualMove","enabled":false}]""", HttpStatusCode.BadRequest, csrf);
        var permissionRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        var viewerPermissions = Assert.Single(permissionRoles, r => r!["id"]!.GetValue<string>() == "viewer")!["permissions"]!.AsArray();
        Assert.Equal("processTypeAdd", Assert.Single(viewerPermissions, p => !((string)p!).StartsWith("view", StringComparison.Ordinal))!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, renameAdmin.StatusCode);
        var adminEdit = new JsonObject { ["roleId"] = "admin", ["name"] = Assert.Single(roles, r => r!["fixed"]!.GetValue<bool>())!["name"]!.GetValue<string>(), ["minutes"] = "23" };
        using var changeAdminTimeout = await Send(savePath, adminEdit.ToJsonString(), csrf);
        Assert.Equal((HttpStatusCode.OK, "saved"), await ResultOf(changeAdminTimeout));
        using var renewedAdmin = await client.GetAsync(rolesPath, Token);
        Assert.Equal(TimeSpan.FromMinutes(23), TicketDuration(renewedAdmin));
        const string deleteRolePath = "/identity/user/roles/delete";
        const string deleteMaintenance = """{"roleId":"maintainer"}""";
        using var invalidDeletion = await Send(deleteRolePath, deleteMaintenance, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDeletion.StatusCode);
        using var protectedDeletion = await Send(deleteRolePath, """{"roleId":"viewer"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "protected"), await ResultOf(protectedDeletion));
        using var deletion = await Send(deleteRolePath, deleteMaintenance, csrf);
        Assert.True(deletion.IsSuccessStatusCode);
        using var repeatDeletion = await Send(deleteRolePath, deleteMaintenance, csrf);
        Assert.Equal((HttpStatusCode.OK, "deleted"), await ResultOf(repeatDeletion)); // 知らないロールは、消えたのと同じ
        var remainingRoles = JsonNode.Parse(await client.GetStringAsync(rolesPath, Token))!.AsArray();
        Assert.DoesNotContain(remainingRoles, r => r!["id"]!.GetValue<string>() == "maintainer");
        const string defaultPath = "/identity/user/roles/default";
        const string chooseOperator = """{"roleId":"operator"}""";
        using var invalidDefaultToken = await Send(defaultPath, chooseOperator, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidDefaultToken.StatusCode);
        using var fixedRole = await Send(defaultPath, """{"roleId":"admin"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, fixedRole.StatusCode);
        using var setOperator = await Send(defaultPath, chooseOperator, csrf);
        Assert.Equal((HttpStatusCode.OK, "changed"), await ResultOf(setOperator));
        using var setViewer = await Send(defaultPath, """{"roleId":"viewer"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "changed"), await ResultOf(setViewer));
        using var noToken = await Send(addPath, """{"userId":"new-user"}""", "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
        using var added = await Send(addPath, """{"userId":" new-user "}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "created"), await ResultOf(added));
        Assert.True(added.Headers.CacheControl?.NoStore);
        var issued = JsonNode.Parse(await added.Content.ReadAsStringAsync(Token))!["temporaryPassword"]!.GetValue<string>();
        using var duplicate = await Send(addPath, """{"userId":"new-user"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "duplicate"), await ResultOf(duplicate));
        using var reserved = await Send(addPath, """{"userId":"setup"}""", csrf);
        Assert.Equal(HttpStatusCode.BadRequest, reserved.StatusCode);
        var updated = JsonNode.Parse(await client.GetStringAsync(new Uri(addPath, UriKind.Relative), Token))!.AsArray();
        var newUser = Assert.Single(updated, row => row!["id"]!.GetValue<string>() == "new-user")!;
        Assert.Equal("viewer", newUser["role"]!.GetValue<string>());
        Assert.True(newUser["mustChangePassword"]!.GetValue<bool>());
        const string rolePath = "/identity/user/users/role";
        using var last = await Send(rolePath, """{"userId":"first","roleId":"viewer"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "lastAdministrator"), await ResultOf(last));
        using var promoted = await Send(rolePath, """{"userId":"new-user","roleId":"admin"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "changed"), await ResultOf(promoted));
        using var restored = await Send(rolePath, """{"userId":"new-user","roleId":"viewer"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "changed"), await ResultOf(restored));
        using var unknownReset = await Send("/identity/user/users/temporary-password", """{"userId":"nobody"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "notFound"), await ResultOf(unknownReset)); // 知らない利用者・ロールも 200 と result（2026-12-21）
        using var unknownUserRole = await Send(rolePath, """{"userId":"nobody","roleId":"viewer"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "notFound"), await ResultOf(unknownUserRole));
        using var unknownDefault = await Send(defaultPath, """{"roleId":"gone"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "notFound"), await ResultOf(unknownDefault));
        using var unknownUnlock = await Send("/identity/user/users/unlock", """{"userId":"nobody","lockToken":"1"}""", csrf);
        Assert.Equal((HttpStatusCode.OK, "notFound"), await ResultOf(unknownUnlock));
        using var logout = await Send("/identity/user/logout", "{}", csrf);
        var viewerCredentials = new JsonObject { ["userId"] = "new-user", ["password"] = issued }.ToJsonString();
        using var viewerLogin = await Send("/identity/user/login", viewerCredentials, await FormToken("/identity/user/form"));
        Assert.Equal(HttpStatusCode.OK, viewerLogin.StatusCode);
        var draftUri = new Uri("/map/draft", UriKind.Relative);
        using var temporaryDraft = await client.GetAsync(draftUri, Token);
        Assert.Equal(HttpStatusCode.Forbidden, temporaryDraft.StatusCode);
        using var viewerReady = await Send("/identity/user/initial-password", """{"password":"viewer-test-password"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.OK, viewerReady.StatusCode);
        TimeSpan? TicketDuration(HttpResponseMessage response)
        {
            var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
            var options = _app!.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get("FlowHub.User");
            var ticket = options.TicketDataFormat.Unprotect(cookie["FlowHub.User=".Length..cookie.IndexOf(';', StringComparison.Ordinal)])!;
            return ticket.Properties.ExpiresUtc - ticket.Properties.IssuedUtc;
        }
        Assert.Equal(TimeSpan.FromDays(7), TicketDuration(viewerReady));
        var accountUri = new Uri("/identity/user/account", UriKind.Relative);
        var currentAccount = JsonNode.Parse(await client.GetStringAsync(accountUri, Token))!;
        Assert.Equal("new-user", currentAccount["userId"]!.GetValue<string>());
        Assert.Equal("閲覧のみ", currentAccount["roleName"]!.GetValue<string>());
        Assert.Equal(ServerRegion.IanaNameOf(TimeZoneInfo.Local), (string?)currentAccount["timeZone"]);
        Assert.Equal("notChosen", (string?)currentAccount["language"]);
        using (var chosen = await Send("/identity/user/language", """{"language":"en"}""", await FormToken("/identity/user/session")))
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        using (var unknownLanguage = await Send("/identity/user/language", """{"language":"fr"}""", await FormToken("/identity/user/session")))
            Assert.Equal(HttpStatusCode.BadRequest, unknownLanguage.StatusCode);
        Assert.Equal("en", (string?)JsonNode.Parse(await client.GetStringAsync(accountUri, Token))!["language"]);
        Assert.Equal("processTypeAdd", Assert.Single(currentAccount["permissions"]!.AsArray(), p => !((string)p!).StartsWith("view", StringComparison.Ordinal))!.GetValue<string>());
        var viewerToken = await FormToken("/identity/user/session");
        using var forbiddenStart = await Send("/system/start", "{}", viewerToken);
        using var forbiddenStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenStart.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenStop.StatusCode);
        Assert.Equal("stopped", await StatusAsync(client));
        var logins = _app!.Services.GetRequiredService<IUserLogins>();
        var adminLogin = Assert.IsType<UserLoginResult.Accepted>(
            await logins.LoginAsync("first", "permanent-test-password", TimeProvider.System.GetUtcNow(), 5, TimeSpan.FromMinutes(15), Token));
        var hideDirectory = new PermissionChange("viewer", "viewUsers", false);
        var hideDraft = new PermissionChange("viewer", "viewMapEdit", false);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [hideDirectory, hideDraft], Token));
        foreach (var path in new[] { "/identity/user/users", "/identity/user/roles", "/map/draft" })
        {
            using var hidden = await client.GetAsync(new Uri(path, UriKind.Relative), Token);
            Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
        }
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session,
            [hideDirectory with { Enabled = true }, hideDraft with { Enabled = true }], Token));
        var editDraft = new PermissionChange("viewer", "mapEdit", true);
        var publishDraft = new PermissionChange("viewer", "mapPublish", true);
        var shared = await GetJsonAsync(client, "/map/draft");
        var draftJson = shared["draft"]!.ToJsonString();
        var revision = (int)shared["revision"]!;
        static string RevisionBody(int value) => new JsonObject { ["revision"] = value }.ToJsonString();
        var content = $$"""{ "revision": {{revision}}, "draft": {{draftJson}} }""";
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft], Token));
        using var noDraft = await Send("/map/draft/publish", RevisionBody(revision), viewerToken);
        Assert.Equal("noSavedDraft", (string?)JsonNode.Parse(await noDraft.Content.ReadAsStringAsync(Token))!["result"]);
        using var suppliedDraft = await Send("/map/draft/publish", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, suppliedDraft.StatusCode);
        using var forbiddenSave = await Send("/map/draft", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenSave.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editDraft, publishDraft with { Enabled = false }], Token));
        using var forbiddenPublish = await Send("/map/draft/publish", content, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenPublish.StatusCode);
        using var savedDraft = await Send("/map/draft", content, viewerToken);
        var savedRevision = (int)JsonNode.Parse(await savedDraft.Content.ReadAsStringAsync(Token))!["revision"]!;
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft, editDraft with { Enabled = false }], Token));
        using var stalePublish = await Send("/map/draft/publish", RevisionBody(revision), viewerToken);
        Assert.Equal("stale", (string?)JsonNode.Parse(await stalePublish.Content.ReadAsStringAsync(Token))!["result"]);
        using var savedPublish = await Send("/map/draft/publish", RevisionBody(savedRevision), viewerToken);
        Assert.Equal("published", (string?)JsonNode.Parse(await savedPublish.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [publishDraft with { Enabled = false }], Token));
        var enableStart = new PermissionChange("viewer", "systemStart", true);
        const string controlPath = "/agvs/AG0001/control";
        const string leaveDetached = """{"status":"assignmentPaused","panel":"A","heading":0}""";
        var basic = new PermissionChange("viewer", "controlBasic", true);
        var advanced = new PermissionChange("viewer", "controlAdvanced", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [basic], Token));
        using var deniedReturn = await Send(controlPath, leaveDetached, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedReturn.StatusCode);
        Assert.Empty(await CommandsAsync(client, -1));
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [advanced, basic with { Enabled = false }], Token));
        using var allowedReturn = await Send(controlPath, leaveDetached, viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedReturn.StatusCode);
        var resetNumber = (await CommandsAsync(client, -1)).Single()!["number"];
        using var positioned = await Send("/agv/AG0001/notifications", $$"""{ "type": "positionResetCompleted", "number": {{resetNumber}} }""", viewerToken);
        positioned.EnsureSuccessStatusCode();
        const string auto = """{"status":"auto"}""";
        using var deniedBasic = await Send(controlPath, auto, viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedBasic.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [basic, advanced with { Enabled = false }], Token));
        using var deniedManual = await Send(controlPath, """{"status":"manual"}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedManual.StatusCode);
        using var allowedBasic = await Send(controlPath, auto, viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedBasic.StatusCode);
        using var paused = await Send(controlPath, """{"status":"assignmentPaused"}""", viewerToken);
        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        using var deniedEmergencyStop = await Send("/agvs/AG0001/emergency-stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedEmergencyStop.StatusCode);
        var manualRequests = new[]
        {
            ("manualMove", "move", """{"destination":"S"}"""),
            ("manualStep", "step", """{"kind":"forward"}"""),
            ("manualCarrier", "carrier", """{"action":"raise"}"""),
        };
        using var anonymousManual = new HttpClient { BaseAddress = client.BaseAddress };
        foreach (var (permission, operation, body) in manualRequests)
        {
            var path = $"/agvs/AG0009/manual/{operation}";
            Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymousManual, path, body)).Status);
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            using var invalidManual = await Send(path, body, "invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidManual.StatusCode);
            foreach (var (required, route, command) in manualRequests)
            {
                using var response = await Send($"/agvs/AG0009/manual/{route}", command, viewerToken);
                Assert.Equal(required == permission ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode); // 権限があれば、知らない AGV（AG0009）として 200 と notFound（2026-12-21）
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
            using var revokedManual = await Send(path, body, viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, revokedManual.StatusCode);
        }
        var recoveryRequests = new[]
        {
            ("alarmClear", "/agvs/AG0009/alarm-clear", "{}"),
            ("positionReset", "/agvs/AG0009/position-reset", """{"panel":"A","heading":0}"""),
        };
        using var anonymousRecovery = new HttpClient { BaseAddress = client.BaseAddress };
        foreach (var (permission, path, body) in recoveryRequests)
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(HttpStatusCode.Unauthorized, (await OperateAsync(anonymousRecovery, path, body)).Status);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            using var invalidRecoveryToken = await Send(path, body, "invalid");
            Assert.Equal(HttpStatusCode.BadRequest, invalidRecoveryToken.StatusCode);
            foreach (var (required, route, command) in recoveryRequests)
            {
                using var response = await Send(route, command, viewerToken);
                Assert.Equal(required == permission ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode); // 権限があれば、知らない AGV（AG0009）として 200 と notFound（2026-12-21）
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
            using var revokedRecovery = await Send(path, body, viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, revokedRecovery.StatusCode);
        }
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStart], Token));
        using var deniedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedStop.StatusCode);
        using var allowedStart = await Send("/system/start", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedStart.StatusCode);
        var order = new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue);
        var transportId = await _system!.Dispatching.RequestTransportAsync(order, Token);
        var cancelPath = $"/transports/{transportId.Value}/cancel";
        using var deniedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedCancel.StatusCode);
        var cancelPermission = new PermissionChange("viewer", "transportCancel", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [cancelPermission], Token));
        using var allowedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.OK, allowedCancel.StatusCode);
        Assert.Equal("canceled", (string?)JsonNode.Parse(await allowedCancel.Content.ReadAsStringAsync(Token))!["result"]);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [cancelPermission with { Enabled = false }], Token));
        using var revokedCancel = await Send(cancelPath, "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, revokedCancel.StatusCode);
        const string stocker = "/devices/AA0001/stocker-setting";
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [new PermissionChange("viewer", "processTypeAdd", false)], Token));
        using var readableDraft = await client.GetAsync(draftUri, Token);
        Assert.Equal(HttpStatusCode.OK, readableDraft.StatusCode);
        var configurationActions = new (string Permission, string Route)[]
        {
            ("processTypeAdd", "/process-types"),
            ("kindEdit", "/kinds/UNKNOWN/edit"),
            ("plateTypeAdd", "/plate-types"),
            ("plateTypeEdit", "/plate-types/UNKNOWN/edit"),
            ("plateTypeDelete", "/plate-types/UNKNOWN/delete"),
            ("processTypeDelete", "/process-types/UNKNOWN/delete"),
            ("varietyAdd", "/varieties"),
            ("varietyEdit", "/varieties/UNKNOWN/edit"),
            ("varietyDelete", "/varieties/UNKNOWN/delete"),
            ("equipmentAdd", "/devices"),
            ("equipmentEdit", "/devices/UNKNOWN/edit"),
            ("equipmentDelete", "/devices/UNKNOWN/delete"),
            ("stationAdd", "/stations"),
            ("stationEdit", "/stations/UNKNOWN/edit"),
            ("stationDelete", "/stations/UNKNOWN/delete"),
            ("stationSelection", "/station-selection"),
            ("arrivalAdd", "/varieties/UNKNOWN/expected-arrivals"),
            ("arrivalRemove", "/expected-arrivals/UNKNOWN/delete"),
            ("workSizeAdd", "/work-sizes"),
            ("workSizeDelete", "/work-sizes/UNKNOWN/delete"),
            ("frameTypeAdd", "/frame-types"),
            ("frameTypeDelete", "/frame-types/UNKNOWN/delete"),
            ("deviceWorkSettingAdd", "/device-work-settings"),
            ("deviceWorkSettingEdit", "/device-work-settings/UNKNOWN/edit"),
            ("deviceWorkSettingDelete", "/device-work-settings/UNKNOWN/delete"),
            ("loaderAdd", "/loaders"),
            ("loaderEdit", "/loaders/UNKNOWN/edit"),
            ("loaderDelete", "/loaders/UNKNOWN/delete"),
            ("recipeAdd", "/recipes"),
            ("recipeEdit", "/recipes/UNKNOWN/edit"),
            ("recipeDelete", "/recipes/UNKNOWN/delete"),
        };
        foreach (var (permission, route) in configurationActions)
        {
            var grant = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant], Token));
            foreach (var action in configurationActions)
            {
                using var response = await Send($"/configuration{action.Route}", "{}", viewerToken);
                if (action.Route == route)
                    Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest);
                else
                    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant with { Enabled = false }], Token));
        }
        foreach (var path in new[] { "/agv-types", "/agv-types/small/edit", "/agv-types/small/delete" })
        {
            using var deniedType = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedType.StatusCode);
        }
        foreach (var path in new[] { "/agv-registrations", "/agv-registrations/AG0001/edit", "/agv-registrations/AG0001/align", "/agv-registrations/AG0001/delete" })
        {
            using var deniedRegistration = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedRegistration.StatusCode);
        }
        const string typeBody = """{"id":"test","name":"試験用","forward":800,"backward":400,"rotation":90,"chargeAt":30,"resumeAt":90,"special":false}""";
        var typeActions = new[]
        {
            ("agvTypeAdd", "/agv-types", typeBody, "saved"),
            ("agvTypeEdit", "/agv-types/test/edit", typeBody, "saved"),
            ("agvTypeDelete", "/agv-types/test/delete", "{}", "deleted"),
        };
        foreach (var permission in new[] { "agvTypeAdd", "agvTypeEdit", "agvTypeDelete", "processTypeAdd" })
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, path, body, expected) in typeActions)
            {
                using var response = await Send(path, body, viewerToken);
                Assert.Equal(permission == required ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
                if (permission == required)
                    Assert.Equal(expected, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!["result"]);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var vehicleActions = new[]
        {
            ("agvAdd", "/agv-registrations", HttpStatusCode.BadRequest),
            ("agvEdit", "/agv-registrations/AG0009/edit", HttpStatusCode.BadRequest),
            ("agvDelete", "/agv-registrations/AG0009/delete", HttpStatusCode.OK),
            ("agvAlign", "/agv-registrations/AG0009/align", HttpStatusCode.OK),
        };
        foreach (var permission in new[] { "agvAdd", "agvEdit", "agvDelete", "agvAlign", "processTypeAdd" })
        {
            var change = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, path, permittedStatus) in vehicleActions)
            {
                using var response = await Send(path, "{}", viewerToken);
                Assert.Equal(permission == required ? permittedStatus : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        foreach (var path in new[] { "/map/draft", "/map/draft/validate", "/map/draft/publish" })
        {
            using var deniedDraft = await Send(path, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedDraft.StatusCode);
        }
        var currentDraft = (await GetJsonAsync(client, "/map/draft"))["draft"]!.ToJsonString();
        foreach (var permission in new[] { "mapValidate", "carrierHeight", "processTypeAdd" })
        {
            var grant = new PermissionChange("viewer", permission, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant], Token));
            using var validation = await Send("/map/draft/validate", $$"""{"draft":{{currentDraft}}}""", viewerToken);
            Assert.Equal(permission == "mapValidate" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, validation.StatusCode);
            using var height = await Send("/map/carrier-heights/S", """{"heightMm":320}""", viewerToken);
            Assert.Equal(permission == "carrierHeight" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, height.StatusCode);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [grant with { Enabled = false }], Token));
        }
        using var deniedHeight = await Send("/map/carrier-heights/S", """{"heightMm":320}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedHeight.StatusCode);
        foreach (var stockPath in new[] { "/consumables", "/consumables/T-9/edit", "/consumables/T-9/delete" })
        {
            using var deniedStock = await Send(stockPath, "{}", viewerToken);
            Assert.Equal(HttpStatusCode.Forbidden, deniedStock.StatusCode);
        }
        const string recordBody = """{"id":"PERM-1","variety":"DR-5","condition":"new","location":{"kind":"station","stationSerialNumber":"ST0001"}}""";
        var stockActions = new[]
        {
            ("stockCreate", "/consumables", recordBody),
            ("stockUpdate", "/consumables/PERM-1/edit", recordBody),
            ("stockDelete", "/consumables/PERM-1/delete", "{}"),
        };
        foreach (var (granted, _, _) in stockActions)
        {
            var change = new PermissionChange("viewer", granted, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, route, body) in stockActions)
            {
                using var response = await Send(route, body, viewerToken);
                Assert.Equal(required == granted ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var actions = new[]
        {
            ("consumableShip", "ship", "{}"),
            ("consumableShip", "cancel-shipment", "{}"),
            ("consumableCorrect", "correct", """{"variety":"DR-5","condition":"new"}"""),
            ("designate", "designate", """{"deviceSerialNumber": "AA0001"}"""),
            ("cancelDesignation", "cancel-designation", "{}"),
        };
        foreach (var (granted, _, _) in actions)
        {
            var change = new PermissionChange("viewer", granted, true);
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change], Token));
            foreach (var (required, route, body) in actions)
            {
                using var response = await Send($"/consumables/T-9/{route}", body, viewerToken);
                Assert.Equal(required == granted ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
            }
            Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [change with { Enabled = false }], Token));
        }
        var editStocker = new PermissionChange("viewer", "stockerSetting", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editStocker], Token));
        using var setStocker = await Send(stocker, """{"counts":[{"variety":"DR-5","count":1}]}""", viewerToken);
        Assert.Equal(HttpStatusCode.OK, setStocker.StatusCode);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [editStocker with { Enabled = false }], Token));
        using var deniedClear = await Send(stocker, """{"counts":[]}""", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedClear.StatusCode);
        Assert.Equal([new StockerLine(new VarietyId("DR-5"), 1, 0)], _system.Consumables.ReadStatuses().Devices.Single().Stocker);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStart with { Enabled = false }], Token));
        using var revokedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, revokedStop.StatusCode);
        Assert.Equal("started", await StatusAsync(client));
        var enableStop = new PermissionChange("viewer", "systemStop", true);
        Assert.Equal(SavePermissionsResult.Saved, await logins.SavePermissionsAsync(adminLogin.Session, [enableStop], Token));
        using var deniedStart = await Send("/system/start", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedStart.StatusCode);
        using var allowedStop = await Send("/system/stop", "{}", viewerToken);
        Assert.Equal(HttpStatusCode.NoContent, allowedStop.StatusCode);
        using var automatic = await client.GetAsync(new Uri("/system/status", UriKind.Relative), Token);
        Assert.Contains(automatic.Headers.GetValues("Set-Cookie"), value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
        using var negotiate = await client.PostAsync(hubUri, null, Token);
        var transport = JsonNode.Parse(await negotiate.Content.ReadAsStringAsync(Token))!;
        Assert.Equal("LongPolling", Assert.Single(transport["availableTransports"]!.AsArray())!["transport"]!.GetValue<string>());
        var connection = Uri.EscapeDataString(transport["connectionToken"]!.GetValue<string>());
        using var poll = await client.GetAsync(new Uri("/hubs/screen?id=" + connection, UriKind.Relative), Token);
        Assert.Equal(HttpStatusCode.OK, poll.StatusCode);
        Assert.Contains(poll.Headers.GetValues("Set-Cookie"), value => value.StartsWith("FlowHub.User=", StringComparison.Ordinal));
        using var denied = await Send(addPath, """{"userId":"another"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var selfPromotion = await Send(rolePath, """{"userId":"new-user","roleId":"admin"}""", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, selfPromotion.StatusCode);
        const string unlockPath = "/identity/user/users/unlock";
        const string unlockBody = """{"userId":"new-user","lockToken":"1"}""";
        using var invalidUnlock = await Send(unlockPath, unlockBody, "invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalidUnlock.StatusCode);
        using var viewerUnlock = await Send(unlockPath, unlockBody, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerUnlock.StatusCode);
        using var deniedDefault = await Send(defaultPath, chooseOperator, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, deniedDefault.StatusCode);
        using var viewerDeletion = await Send(deleteRolePath, chooseOperator, await FormToken("/identity/user/session"));
        using var viewerSave = await Send(savePath, newRole, await FormToken("/identity/user/session"));
        await CheckPermissions(manual, HttpStatusCode.Forbidden, await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.Forbidden, viewerSave.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, viewerDeletion.StatusCode);
    }

    [Fact]
    public async Task ログアウトしたらそのログインのCookieはあとから使えずほかのログインはそのまま()
    {
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        var cookie = _cookies.GetCookies(client.BaseAddress!).Single(c => c.Name == "FlowHub.User").Value;
        using var other = new HttpClient { BaseAddress = client.BaseAddress };
        var otherCookie = await LoginAsync(other, "screen", "screen-test-password");

        using var logout = await Send("/identity/user/logout", "{}", await FormToken("/identity/user/session"));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        // ログアウトの前に写しておいた Cookie（出し直されたもの、持ち出されたもの）は、もう使えない
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithCookieAsync(client.BaseAddress!, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithCookieAsync(client.BaseAddress!, otherCookie)).StatusCode); // ほかの端末のログインはそのまま
    }

    [Theory]
    [InlineData("/identity/user/users", """{"userId":"csrf-user"}""")]
    [InlineData("/identity/user/users/temporary-password", """{"userId":"nobody"}""")]
    [InlineData("/identity/user/users/role", """{"userId":"nobody","roleId":"viewer"}""")]
    [InlineData("/identity/user/users/unlock", """{"userId":"nobody","lockToken":"1"}""")]
    [InlineData("/identity/user/roles/permissions", """[{"roleId":"viewer","permission":"manualMove","enabled":true}]""")]
    [InlineData("/identity/user/roles/save", """{"name":"CSRF","minutes":"480"}""")]
    [InlineData("/identity/user/roles/delete", """{"roleId":"gone"}""")]
    [InlineData("/identity/user/roles/default", """{"roleId":"gone"}""")]
    [InlineData("/identity/user/password", """{"currentPassword":"screen-test-password","password":"another-test-password"}""")]
    [InlineData("/identity/user/language", """{"language":"en"}""")]
    [InlineData("/identity/user/logout", "{}")]
    [InlineData("/messages/seen", """{"seenUpTo":0}""")]
    public async Task ログインしていてもCSRFトークンが正しくない頼みは断る(string path, string body)
    {
        var system = await StartAsync();
        await ServeSignedInScreenAsync(system);

        using var refused = await Send(path, body, "wrong-token");
        using var accepted = await Send(path, body, await FormToken("/identity/user/session"));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.True(accepted.IsSuccessStatusCode, $"{path}：{accepted.StatusCode}"); // 断ったのは、中身のせいではない
    }
}
