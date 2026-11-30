using System;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Orch.Services.Support;
using Npgsql;
using Xunit;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>The diet gate build job's own connections (staging checkpoint 12, X2); <see cref="DietGateStorePostgresTests"/> checks them on a server.</summary>
    public class DietGateConnectionTests
    {
        [Fact]
        public void The_build_jobs_connection_string_names_the_job_keeps_the_given_options_and_adds_keepalives_and_the_idle_timeout_without_pooling()
        {
            var built = new NpgsqlConnectionStringBuilder(DietGateConnection.Of("Host=db;Database=nom;Username=nom;Options=-c search_path=public", 120));

            built.ApplicationName.Should().Be(DietGateConnection.InstanceName).And.StartWith(DietGateConnection.ApplicationName + " ");
            DietGateConnection.InstanceName.Length.Should().BeLessThanOrEqualTo(63, "Postgres keeps 63 bytes of an application name");
            built.Pooling.Should().BeFalse("a cycle stopped on shutdown closes its connection instead of handing it back to a pool");
            built.TcpKeepAlive.Should().BeTrue();
            built.Options.Should().StartWith("-c search_path=public ")
                .And.Contain("-c tcp_keepalives_idle=30").And.Contain("-c tcp_keepalives_interval=10").And.Contain("-c tcp_keepalives_count=3")
                .And.Contain("-c idle_in_transaction_session_timeout=120000");
            new NpgsqlConnectionStringBuilder(DietGateConnection.Of("Host=db")).Options.Should().Contain($"idle_in_transaction_session_timeout={DietGateConnection.DefaultIdleInTransactionSeconds * 1000}");
        }

        [Fact]
        public void Off_postgres_the_job_uses_the_context_it_was_given()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

            DietGateConnection.ContextFor(db).Should().BeNull();
        }

        [Fact]
        public void On_postgres_the_job_gets_a_context_of_its_own_on_its_connection_string_with_the_given_command_timeout()
        {
            using var scoped = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql("Host=db;Database=nom;Username=nom", o => o.CommandTimeout(77)).Options);

            using var own = DietGateConnection.ContextFor(scoped, 300)!;

            new NpgsqlConnectionStringBuilder(own.Database.GetConnectionString()).ApplicationName.Should().Be(DietGateConnection.InstanceName);
            own.Database.GetCommandTimeout().Should().Be(77);
        }
    }
}
