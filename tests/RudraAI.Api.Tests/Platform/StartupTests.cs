using System.Net.Sockets;
using Npgsql;
using RudraAI.Api.Infrastructure;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Platform;

public class StartupTests
{
    private static PostgresException Postgres(string code) => new("message", "FATAL", "FATAL", code);

    [Fact]
    public void A_refused_password_is_recognised_and_never_retried()
    {
        foreach (var code in (string[])["28P01", "28000"])
        {
            Assert.True(DbSeeder.IsLoginRefused(Postgres(code)));
            Assert.True(DbSeeder.IsLoginRefused(new InvalidOperationException("wrapped", Postgres(code))));
            Assert.False(DbSeeder.IsNotReadyYet(Postgres(code)));
        }
    }

    [Fact]
    public void Only_a_database_that_is_still_starting_is_waited_for()
    {
        Assert.True(DbSeeder.IsNotReadyYet(new NpgsqlException("connect", new SocketException())));
        Assert.True(DbSeeder.IsNotReadyYet(new InvalidOperationException("transient", new NpgsqlException("connect"))));
        Assert.True(DbSeeder.IsNotReadyYet(Postgres("57P03")));

        Assert.False(DbSeeder.IsLoginRefused(Postgres("57P03")));
        Assert.False(DbSeeder.IsNotReadyYet(Postgres("42P07")));
        Assert.False(DbSeeder.IsNotReadyYet(new InvalidOperationException("pending model changes")));
    }

    [Fact]
    public void Env_file_values_keep_their_quotes_and_hashes()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                # comment
                Plain=a#b #c
                ConnectionStrings__Default=Host=db;Password="a;b"
                Double="in quotes"
                Admin__InitialPassword='pa$s"'
                Empty=
                """);

            var values = EnvFile.Load(path);

            Assert.Equal("a#b #c", values["Plain"]);
            Assert.Equal("Host=db;Password=\"a;b\"", values["ConnectionStrings:Default"]);
            Assert.Equal("in quotes", values["Double"]);
            Assert.Equal("pa$s\"", values["Admin:InitialPassword"]);
            Assert.Equal("", values["Empty"]);
            Assert.Equal(5, values.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private const string MemInfo = "MemTotal:       16000000 kB\nMemFree:          100000 kB\nMemAvailable:    8000000 kB\n";

    [Fact]
    public void Memory_is_the_hosts_without_a_container_limit()
    {
        (double, double)? host = (16000000d * 1024, 8000000d * 1024);

        Assert.Equal(host, SystemMetricsReader.ReadMemory(MemInfo, null, null, null));
        Assert.Equal(host, SystemMetricsReader.ReadMemory(MemInfo, "max\n", "1000\n", "inactive_file 10\n"));
        Assert.Null(SystemMetricsReader.ReadMemory("unexpected", null, null, null));
    }

    [Fact]
    public void Memory_respects_a_container_limit()
    {
        Assert.Equal((1000d, 700d),
            SystemMetricsReader.ReadMemory(MemInfo, "1000\n", "500\n", "anon 300\ninactive_file 200\n"));
        Assert.Equal((1000d, 0d), SystemMetricsReader.ReadMemory(MemInfo, "1000\n", "1200\n", null));
    }
}
