using System.Reflection;
using System.Security.Claims;
using Api.Mcp;
using Api.Me;
using Bfs.Seed.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Api.Tests;

public class AuthTests
{
    [Fact]
    public void RequiredCapabilities_AreDefinedInProjectYaml()
    {
        // Ein Tippfehler in [RequireCapability] ließe die App in Azure nicht starten; hier fällt er schon im Build auf.
        var map = SeedCapabilityMap.Load(Path.Combine(AppContext.BaseDirectory, "project.yaml"));

        Assert.Empty(SeedCapabilityCheck.FindUnknownCapabilities(map, typeof(MeFunction).Assembly));
    }

    [Fact]
    public void Me_IsReachableWithoutRole()
    {
        // Mit auth.assignmentRequired: false zeigt das Frontend „Kein Zugriff“ nur, wenn GET /api/me
        // auch ohne Rolle mit 200 antwortet; mit true bekommt ohne Rolle niemand ein Token.
        Assert.NotNull(typeof(MeFunction).GetCustomAttribute<AllowWithoutRoleAttribute>());
    }

    [Fact]
    public void FahrplanTools_RequireCapability()
    {
        Assert.Equal("fahrplan.read", typeof(FahrplanTools).GetCustomAttribute<RequireCapabilityAttribute>()?.Capability);
    }

    [Fact]
    public void Me_ReturnsRolesAndCapabilities()
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("name", "Erika Muster"),
                    new Claim(SeedClaimTypes.Role, "Reisende"),
                    new Claim(SeedClaimTypes.Capability, "fahrplan.read"),
                ],
                "test")),
        };

        var result = Assert.IsType<OkObjectResult>(new MeFunction().Run(http.Request));

        var user = Assert.IsType<SeedUserInfo>(result.Value);
        Assert.Equal("Erika Muster", user.Name);
        Assert.Equal(["Reisende"], user.Roles);
        Assert.Equal(["fahrplan.read"], user.Capabilities);
    }
}
