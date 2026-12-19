using System.Globalization;
using System.Net;
using System.Net.Sockets;
using cl2j.Database.Databases;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using SqlServerDatabase = cl2j.Database.SqlServer.SqlServerDatabase;

namespace cl2j.Database.IntegrationTests
{
    /// <summary>
    ///     What a connection the library opens does with a connection string that says nothing:
    ///     the defaults are the driver's, and a major version of the driver changes them.
    /// </summary>
    [Collection(SqlServerCollection.Name)]
    public class SqlClientDefaultsTests(SqlServerFixture fixture)
    {
        private SqlConnectionStringBuilder ConnectionString() => new(fixture.ConnectionString);

        private static SqlServerDatabase Database(SqlConnectionStringBuilder connectionString)
            => new(connectionString.ConnectionString, new DatabaseOptions(), NullLogger.Instance, new cl2j.Database.SqlServer.SqlServerCommandBuilder());

        [Theory]
        [InlineData(null, true)]
        [InlineData(false, false)]
        public async Task MultiSubnetFailover_is_on_unless_the_connection_string_turns_it_off(bool? configured, bool expected)
        {
            var connectionString = ConnectionString();
            if (configured is { } value)
                connectionString.MultiSubnetFailover = value;

            await using var session = await Database(connectionString).OpenSession(TestContext.Current.CancellationToken);
            var connection = session.Connection;

            Assert.Equal(expected, new SqlConnectionStringBuilder(connection.ConnectionString).MultiSubnetFailover);
        }

        //The server of the container signs its own certificate, which is what the default refuses.
        [Fact]
        public async Task The_connection_is_encrypted_and_the_server_certificate_checked_by_default()
        {
            var connectionString = ConnectionString();
            connectionString.Remove("TrustServerCertificate");

            Assert.Equal(SqlConnectionEncryptOption.Mandatory, connectionString.Encrypt);
            Assert.False(connectionString.TrustServerCertificate);
            Assert.Equal(SqlAuthenticationMethod.NotSpecified, connectionString.Authentication);

            var failure = await Assert.ThrowsAsync<SqlException>(() => Database(connectionString).OpenSession(TestContext.Current.CancellationToken));

            //The reason is the inner exception's.
            Assert.Contains("certificate", failure.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        //What a server of Microsoft Entra is asked to sign in with. Without a provider the open fails,
        //and only such a server gets that far.
        [Fact]
        public void Microsoft_Entra_authentication_needs_a_package_of_its_own()
            => Assert.Null(SqlAuthenticationProvider.GetProvider(SqlAuthenticationMethod.ActiveDirectoryDefault));

        [Fact]
        public async Task The_type_system_of_SQL_Server_2005_can_no_longer_be_asked_for()
        {
            var connectionString = ConnectionString();
            connectionString.TypeSystemVersion = "SQL Server 2005";

            await Assert.ThrowsAsync<ArgumentException>(() => Database(connectionString).OpenSession(TestContext.Current.CancellationToken));
        }

        //The pool logs in one connection at a time: the second open waits 5 of its 8 seconds for the
        //first, then logs in itself, which takes 5 more. 3 are left.
        [Fact]
        public async Task The_wait_for_a_pooled_connection_counts_against_the_connect_timeout()
        {
            await using var proxy = SlowServer();
            var connectionString = Through(proxy, nameof(The_wait_for_a_pooled_connection_counts_against_the_connect_timeout));
            //One login is then given all that is left of the timeout: see the test below.
            connectionString.MultiSubnetFailover = false;
            var database = Database(connectionString);

            var first = database.OpenSession(TestContext.Current.CancellationToken);
            var second = database.OpenSession(TestContext.Current.CancellationToken);
            await using var opened = await first;
            var failure = await Record.ExceptionAsync(async () => await (await second).DisposeAsync());

            Assert.NotNull(failure);
            Assert.Contains("timeout", failure.Message, StringComparison.OrdinalIgnoreCase);
        }

        //MultiSubnetFailover gives each attempt a share of the Connect Timeout that grows from one
        //attempt to the next, the first 0.64 s of the 8 here: a server that always takes 5 s to
        //answer is never waited for long enough.
        [Theory]
        [InlineData(null, false)]
        [InlineData(false, true)]
        public async Task A_server_slow_to_answer_is_waited_for_only_without_MultiSubnetFailover(bool? configured, bool opens)
        {
            await using var proxy = SlowServer();
            var connectionString = Through(proxy, $"{nameof(A_server_slow_to_answer_is_waited_for_only_without_MultiSubnetFailover)} {opens}");
            if (configured is { } value)
                connectionString.MultiSubnetFailover = value;

            var failure = await Record.ExceptionAsync(async () => await (await Database(connectionString).OpenSession(TestContext.Current.CancellationToken)).DisposeAsync());

            Assert.Equal(opens, failure is null);
            if (failure is not null)
                Assert.Contains("timeout", failure.Message, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The server of the fixture, answering each new connection after 5 seconds.</summary>
        private SlowLoginProxy SlowServer()
        {
            var server = ConnectionString().DataSource.Split(',');
            return new SlowLoginProxy(server[0], int.Parse(server[1], CultureInfo.InvariantCulture), TimeSpan.FromSeconds(5));
        }

        private SqlConnectionStringBuilder Through(SlowLoginProxy proxy, string pool)
        {
            var connectionString = ConnectionString();
            connectionString.DataSource = $"127.0.0.1,{proxy.Port}";
            connectionString.ConnectTimeout = 8;
            //A pool of its own.
            connectionString.ApplicationName = pool;
            return connectionString;
        }

        /// <summary>Forwards to the server, after a delay for each new connection.</summary>
        private sealed class SlowLoginProxy : IAsyncDisposable
        {
            private readonly TcpListener listener = new(IPAddress.Loopback, 0);
            private readonly CancellationTokenSource stop = new();
            private readonly Task accepting;

            public SlowLoginProxy(string host, int port, TimeSpan delay)
            {
                listener.Start();
                accepting = Accept(host, port, delay);
            }

            public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

            private async Task Accept(string host, int port, TimeSpan delay)
            {
                var connections = new List<Task>();
                try
                {
                    while (true)
                        connections.Add(Forward(await listener.AcceptTcpClientAsync(stop.Token), host, port, delay));
                }
                catch (OperationCanceledException)
                {
                    await Task.WhenAll(connections);
                }
            }

            private async Task Forward(TcpClient client, string host, int port, TimeSpan delay)
            {
                using var from = client;
                using var to = new TcpClient();
                try
                {
                    await Task.Delay(delay, stop.Token);
                    await to.ConnectAsync(host, port, stop.Token);
                    await Task.WhenAny(
                        from.GetStream().CopyToAsync(to.GetStream(), stop.Token),
                        to.GetStream().CopyToAsync(from.GetStream(), stop.Token));
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException)
                {
                    //The client gave up, or the test is over.
                }
            }

            public async ValueTask DisposeAsync()
            {
                await stop.CancelAsync();
                await accepting;
                listener.Stop();
                stop.Dispose();
            }
        }
    }
}
