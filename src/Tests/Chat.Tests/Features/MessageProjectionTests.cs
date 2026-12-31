using System.Text.Json;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Chat.Data;
using FSH.Modules.Chat.Domain;
using FSH.Modules.Chat.Features.v1.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Chat.Tests.Features;

public class MessageProjectionTests
{
    private static ChatDbContext CreateContext()
    {
        var accessor = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        accessor.MultiTenantContext.Returns(new MultiTenantContext<AppTenantInfo>(new AppTenantInfo()));

        // Never opened: the tests only read the generated SQL.
        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql("Host=unit;Database=unit;Username=unit;Password=unit")
            .Options;

        var settings = Options.Create(new DatabaseOptions
        {
            Provider = DbProviders.PostgreSQL,
            ConnectionString = string.Empty,
            MigrationsAssembly = "FSH.Starter.Migrations.PostgreSQL",
        });

        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        return new ChatDbContext(accessor, options, settings, environment);
    }

    // Mentions are auto-included with the entity but are not part of MessageDto. Joining them
    // multiplies the rows of every message by its number of mentions.
    [Fact]
    public void MessageToDtoExpression_Should_Not_Join_Mentions()
    {
        using var context = CreateContext();

        var sql = context.Messages.AsNoTracking().Select(ChatMappers.MessageToDtoExpression()).ToQueryString();

        sql.ShouldContain("\"MessageAttachments\"");
        sql.ShouldContain("\"MessageReactions\"");
        sql.ShouldNotContain("\"MessageMentions\"");
    }

    [Fact]
    public void MessageToDtoExpression_Should_Match_ToDto()
    {
        var message = Message.Create(Guid.CreateVersion7(), "u1", "hi @bob", mentions: [new("bob", 3, 4)]);
        message.AddAttachment(null, "https://files.test/a.png", "image/png", "a.png", 42);
        message.AddReaction("u2", "👍");
        message.Pin("admin");

        var projected = ChatMappers.MessageToDtoExpression().Compile()(message);

        JsonSerializer.Serialize(projected).ShouldBe(JsonSerializer.Serialize(message.ToDto()));
    }
}
