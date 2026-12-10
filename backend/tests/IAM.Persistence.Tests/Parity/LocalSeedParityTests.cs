using IAM.BuildingBlocks.Persistence;
using IAM.BuildingBlocks.Security;
using IAM.Modules.Account.Application.Accounts;
using IAM.Modules.Administration.Domain.Access;
using IAM.Modules.Audit.Infrastructure;
using IAM.Modules.Catalog.Application.Applications;
using IAM.Modules.Catalog.Application.Entitlements;
using IAM.Modules.Identity.Contracts;
using IAM.Modules.Identity.Infrastructure;
using IAM.Modules.Identity.Infrastructure.Persistence;
using IAM.Modules.Lifecycle.Infrastructure;
using IAM.Modules.Lifecycle.Infrastructure.HrEvents;
using IAM.Modules.Lifecycle.Infrastructure.Persistence;
using IAM.Modules.Policy.Application.Changes;
using IAM.Modules.Policy.Application.Matrix;
using IAM.Tools.LocalSeed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace IAM.Persistence.Tests.Parity;

/// <summary>
/// The local seed's own database: there is one approval matrix per deployment, and other parity tests expect none to be active, so the
/// seed never shares their database (DL-126).
/// </summary>
[CollectionDefinition(Name)]
public sealed class LocalSeedDatabaseGroup : ICollectionFixture<ParityDatabase>
{
    public const string Name = "Local seed parity";
}

/// <summary>
/// DL-126 (P0-014): the seed tool builds the blueprint's dataset through the modules' own services, as a maker, a different checker and an
/// owner, with permissions decided by the default roles (policy and application author for the maker, their checkers for the checker);
/// the people arrive through the real HR sync; a second run changes nothing.
/// </summary>
[Collection(LocalSeedDatabaseGroup.Name)]
[Trait("Category", "DatabaseParity")]
public sealed class LocalSeedParityTests(ParityDatabase db) : IDisposable
{
    private const string Maker = "seed-maker";
    private const string Checker = "seed-checker";
    private const string Owner = "seed-owner";

    private static readonly HrHashKeyring Keys = new("k1", new Dictionary<string, byte[]> { ["k1"] = Enumerable.Repeat((byte)7, 32).ToArray() });

    private readonly string _directory = Directory.CreateTempSubdirectory("iam-seed-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task TheSeedBuildsTheBlueprintDatasetThroughTheModulesAndASecondRunChangesNothing()
    {
        var actors = new SeedActors(Maker, Checker, Owner);
        SeedReport first;
        await using (var services = Services())
        {
            first = await new SeedRunner(services, actors).RunAsync(Ct);
        }

        // 3 attributes, 1 workgroup, 4 applications, 20 entitlements, 1 naming rule (DL-129), 2 SoD rules, 1 birthright policy, 1 matrix.
        first.ShouldSatisfyAllConditions(
            r => r.Created.ShouldBe(33, string.Join('\n', r.Lines)),
            r => r.Existing.ShouldBe(0),
            r => r.Entitlements.Count.ShouldBe(20),
            r => r.Applications.Count.ShouldBe(4));

        await using (var services = Services())
        {
            await using var scope = services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SeedActor>().Act(Maker);
            var catalog = scope.ServiceProvider.GetRequiredService<IAttributeCatalog>();
            foreach (var attribute in SeedPlan.Attributes)
            {
                (await catalog.FindPublishedByKeyAsync(attribute.Key, Ct)).ShouldNotBeNull().SourceSystem.ShouldBe(SeedPlan.HrSource);
            }

            var applications = scope.ServiceProvider.GetRequiredService<IApplicationCatalogAdministration>();
            var entitlements = scope.ServiceProvider.GetRequiredService<IEntitlementCatalogAdministration>();
            foreach (var application in SeedPlan.Applications)
            {
                (await applications.FindAsync(application.Key, Ct)).ShouldNotBeNull().ShouldSatisfyAllConditions(
                    a => a.IsActive.ShouldBeTrue(), a => a.Active.ShouldNotBeNull().Owner.ShouldBe(Owner));
                foreach (var entitlement in application.Entitlements)
                {
                    var view = (await entitlements.FindAsync(application.Key, entitlement.Key, Ct)).ShouldNotBeNull();
                    view.ShouldSatisfyAllConditions(
                        e => e.IsActive.ShouldBeTrue(),
                        e => e.Active.ShouldNotBeNull().OwnerAcceptedBy.ShouldBe(Owner, "the named owner accepted it, not the seed's maker"),
                        e => e.Active!.Privileged.ShouldBe(entitlement.Privileged));
                }
            }

            (await scope.ServiceProvider.GetRequiredService<ISodRuleAdministration>().ListAsync(Ct))
                .Where(r => r.Key.StartsWith("seed_", StringComparison.Ordinal)).Select(r => r.State).ShouldBe(["Active", "Active"]);
            (await scope.ServiceProvider.GetRequiredService<IBirthrightPolicyAdministration>().ListAsync(Ct))
                .ShouldContain(p => p.Key == SeedPlan.BirthrightKey && p.ActiveVersion == 1 && p.DraftVersion == null);
            (await scope.ServiceProvider.GetRequiredService<IApprovalMatrixAdministration>().FindAsync(Ct)).ShouldNotBeNull().Active.ShouldNotBeNull();

            // DL-129: the directory's Primary accounts are named by an active rule, so a seed joiner can request access with a new account.
            var naming = (await scope.ServiceProvider.GetRequiredService<IAccountAdministration>()
                .FindNamingRuleAsync(first.Applications[SeedPlan.DirectoryApplication], SeedPlan.NamedAccountType, Ct)).ShouldNotBeNull();
            naming.ShouldSatisfyAllConditions(
                n => n.Draft.ShouldBeNull(),
                n => n.Active.ShouldNotBeNull().Parts.Select(p => p.Attribute).OfType<string>().ShouldBe([SeedPlan.CompanyKey, SeedPlan.DepartmentKey, SeedPlan.SubgroupKey]));
        }

        // Every change has its maker and a different checker in the audit trail; the seed has no identity of its own.
        await using (var audit = TestSupport.CreateAudit(db.Provider, db.AuditAppConnectionString))
        {
            var actorsSeen = await audit.Events.AsNoTracking().Select(e => e.ActorId).Distinct().ToListAsync(Ct);
            actorsSeen.ShouldBeSubsetOf([Maker, Checker, Owner]);
            (await audit.Events.AsNoTracking().CountAsync(e => e.ActorId == Checker && e.Action.EndsWith("approved"), Ct)).ShouldBeGreaterThanOrEqualTo(32);
        }

        // Again: everything is found, nothing is made, the matrix is kept.
        await using (var services = Services())
        {
            var second = await new SeedRunner(services, actors).RunAsync(Ct);
            second.ShouldSatisfyAllConditions(r => r.Created.ShouldBe(0), r => r.Existing.ShouldBe(33));
        }

        // The people: through the real HR sync (DL-111), with their codes and leading zeros as sent.
        SeedFiles.WriteHrFile(_directory, TimeProvider.System).ShouldBeTrue();
        SeedFiles.WriteHrFile(_directory, TimeProvider.System).ShouldBeFalse("an HR event is never resent with other content");
        await using (var sync = HrSync())
        {
            var pass = await sync.GetRequiredService<HrSync>().RunOnceAsync(Ct);
            pass.ShouldSatisfyAllConditions(p => p.Read.ShouldBe(SeedPlan.PersonCount), p => p.Recorded.ShouldBe(SeedPlan.PersonCount), p => p.Rejected.ShouldBe(0));
        }

        await using (var identity = TestSupport.CreateIdentity(db.Provider, db.IdentityAppConnectionString))
        {
            (await identity.People.CountAsync(Ct)).ShouldBe(SeedPlan.PersonCount);
            async Task<List<string>> ValuesAsync(string key)
            {
                var id = first.Attributes[key];
                return await identity.PersonAttributeValues.AsNoTracking().Where(v => v.AttributeDefinitionId == id).Select(v => v.Value).Distinct().ToListAsync(Ct);
            }

            (await ValuesAsync(SeedPlan.CompanyKey)).Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Companies);
            (await ValuesAsync(SeedPlan.DepartmentKey)).Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Departments);
            (await ValuesAsync(SeedPlan.SubgroupKey)).Order(StringComparer.Ordinal).ShouldBe(SeedPlan.Subgroups);
        }
    }

    // ---- Composition -------------------------------------------------------------------------------------------------------

    /// <summary>The tool's composition, with the parity logins and the default roles assigned to the maker and checker.</summary>
    private ServiceProvider Services()
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(TestAudit.Configuration)
            .AddInMemoryCollection([new(DatabaseProviderSetting.Key, db.Provider.ToString())])
            .Build();
        return LocalSeedTool.Compose(configuration, services =>
        {
            services.AddSingleton<IIamConnectionStrings>(new SeedLogins(db));
            services.AddSingleton<IPermissionEvaluator>(new DefaultRoles());
        });
    }

    private ServiceProvider HrSync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Keys);
        services.AddSingleton<IIamDatabaseProvider>(TestSupport.ProviderFor(db.Provider));
        services.AddSingleton<IIamConnectionStrings>(new HrLogins(db));
        services.AddSingleton<IAuditActorAccessor>(new FixedActor("system:hr-sync"));
        services.AddSingleton<IPermissionEvaluator>(new DefaultRoles());
        services.AddAuditInfrastructure(TestAudit.Configuration);
        services.AddIdentityInfrastructure();
        services.AddLifecycleInfrastructure();
        services.AddMockHrSync(MockHrSettings.Create(SeedPlan.HrSource, Path.Combine(_directory, SeedFiles.HrFileName)), HrSyncSettings.Create(null, null));
        return services.BuildServiceProvider();
    }

    /// <summary>Permissions as production decides them: the stored default roles, assigned as the runbook says.</summary>
    private sealed class DefaultRoles : IPermissionEvaluator
    {
        private static readonly AccessModel Model = AccessModel.Load(
            AccessModel.Defaults().Roles,
            [
                new Assignment(Maker, AccessModel.PolicyAuthor), new Assignment(Maker, AccessModel.ApplicationAdministrator),
                new Assignment(Checker, AccessModel.PolicyChecker), new Assignment(Checker, AccessModel.ApplicationChecker),
            ],
            AccessModel.Defaults().IncompatiblePairs,
            1);

        public Task<bool> CanAsync(string subject, string action, CancellationToken cancellationToken) => Task.FromResult(Model.Can(subject, action));
    }

    private sealed class SeedLogins(ParityDatabase db) : IIamConnectionStrings
    {
        public string ForSchema(string schema) => schema switch
        {
            "identity" => db.IdentityAppConnectionString,
            "organization" => db.OrganizationAppConnectionString,
            "catalog" => db.CatalogAppConnectionString,
            "policy" => db.PolicyAppConnectionString,
            "configuration" => db.AdministrationAppConnectionString,
            "audit" => db.AuditAppConnectionString,
            "account" => db.AccountAppConnectionString,
            _ => throw new InvalidOperationException($"The seed uses no {schema} login."),
        };
    }

    private sealed class HrLogins(ParityDatabase db) : IIamConnectionStrings
    {
        public string ForSchema(string schema) => schema switch
        {
            LifecycleDbContext.SchemaName => db.LifecycleAppConnectionString,
            IdentityDbContext.SchemaName => db.IdentityHrConnectionString,
            _ => throw new InvalidOperationException($"The HR sync uses no {schema} login."),
        };
    }
}
