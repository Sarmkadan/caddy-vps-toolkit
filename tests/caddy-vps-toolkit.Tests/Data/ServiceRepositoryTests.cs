#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using CaddyVpsToolkit.Core;
using CaddyVpsToolkit.Data;
using CaddyVpsToolkit.Domain.Models;
using FluentAssertions;
using Xunit;

namespace CaddyVpsToolkit.Tests.Data
{
    /// <summary>
    /// Tests for the ServiceRepository class.
    /// </summary>
    public sealed class ServiceRepositoryTests : IDisposable
    {
        private readonly ServiceRepository _sut;
        private readonly string _tempDbPath;

        /// <summary>
        /// Initializes a new instance of the <see cref="ServiceRepositoryTests"/> class.
        /// </summary>
        public ServiceRepositoryTests()
        {
            // Ensure the directory for the static AppConstants.DatabasePath exists to avoid constructor crash
            var defaultDbPath = CaddyVpsToolkit.Core.AppConstants.DatabasePath;
            var defaultDir = Path.GetDirectoryName(defaultDbPath);
            if (!string.IsNullOrEmpty(defaultDir) && !Directory.Exists(defaultDir))
            {
                Directory.CreateDirectory(defaultDir);
            }
            
            _sut = new ServiceRepository();
            
            // Use reflection to set to an in-memory database shared across connections
            var connectionStringField = typeof(ServiceRepository).GetField("_connectionString", BindingFlags.NonPublic | BindingFlags.Instance);
            connectionStringField?.SetValue(_sut, $"Data Source=file:testdb_{Guid.NewGuid()}?mode=memory&cache=shared;Version=3;");
            
            // Call InitializeDatabase again to create tables in the memory db
            var initMethod = typeof(ServiceRepository).GetMethod("InitializeDatabase", BindingFlags.NonPublic | BindingFlags.Instance);
            initMethod?.Invoke(_sut, null);
        }

        /// <summary>
        /// Tests that adding a service inserts it and returns the correct ID.
        /// </summary>
        [Fact]
        public async Task AddAsync_ShouldInsertAndReturnId()
        {
            // Arrange
            var service = new ManagedService
            {
                Name = "IntegrationTestService",
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = 8080
            };

            // Act
            var result = await _sut.AddAsync(service);

            // Assert
            result.Should().NotBeNullOrWhiteSpace();
            result.Should().Be(service.Id);
        }

        /// <summary>
        /// Tests that getting a service by ID returns the inserted service.
        /// </summary>
        [Fact]
        public async Task GetByIdAsync_ShouldReturnInsertedService()
        {
            // Arrange
            var service = new ManagedService
            {
                Name = "GetTestService",
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = 8081
            };
            await _sut.AddAsync(service);

            // Act
            var retrieved = await _sut.GetByIdAsync(service.Id);

            // Assert
            retrieved.Should().NotBeNull();
            retrieved.Name.Should().Be("GetTestService");
            retrieved.Port.Should().Be(8081);
        }

        /// <summary>
        /// Tests that updating a service modifies the existing service.
        /// </summary>
        [Fact]
        public async Task UpdateAsync_ShouldModifyExistingService()
        {
            // Arrange
            var service = new ManagedService
            {
                Name = "UpdateTestService",
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = 8082
            };
            await _sut.AddAsync(service);

            // Act
            service.Description = "Updated Description";
            service.Port = 9090;
            var updateResult = await _sut.UpdateAsync(service);
            var retrieved = await _sut.GetByIdAsync(service.Id);

            // Assert
            updateResult.Should().BeTrue();
            retrieved.Description.Should().Be("Updated Description");
            retrieved.Port.Should().Be(9090);
        }

        /// <summary>
        /// Tests that deleting a service removes it.
        /// </summary>
        [Fact]
        public async Task DeleteAsync_ShouldRemoveService()
        {
            // Arrange
            var service = new ManagedService
            {
                Name = "DeleteTestService",
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = 8083
            };
            await _sut.AddAsync(service);

            // Act
            var deleteResult = await _sut.DeleteAsync(service.Id);
            var retrieved = await _sut.GetByIdAsync(service.Id);

            // Assert
            deleteResult.Should().BeTrue();
            retrieved.Should().BeNull();
        }

        /// <summary>
        /// Tests that getting the count of services returns the correct count.
        /// </summary>
        [Fact]
        public async Task GetCountAsync_ShouldReturnCorrectCount()
        {
            // Arrange
            var initialCount = await _sut.GetCountAsync();
            var service = new ManagedService
            {
                Name = "CountTestService",
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = 8084
            };
            await _sut.AddAsync(service);

            // Act
            var newCount = await _sut.GetCountAsync();

            // Assert
            newCount.Should().Be(initialCount + 1);
        }

        /// <summary>
        /// Tests that the health check and exposed ports survive an add followed by a read.
        /// </summary>
        [Fact]
        public async Task AddAsync_ShouldRoundTripHealthCheckAndExposedPorts()
        {
            // Arrange
            var service = CreateService("HealthRoundTripService", 8085);
            service.HealthCheck = new HealthCheckConfig
            {
                Type = HealthCheckType.Http,
                Endpoint = "/health",
                IntervalSeconds = 15,
                ExpectedHttpStatus = 204
            };
            service.ExposedPorts = new List<ServicePort>
            {
                new ServicePort { InternalPort = 8443, ExternalPort = 443, Protocol = PortProtocol.Tcp, Description = "tls", IsPublic = true }
            };

            // Act
            await _sut.AddAsync(service);
            var retrieved = await _sut.GetByIdAsync(service.Id);

            // Assert
            retrieved.HealthCheck.Should().NotBeNull();
            retrieved.HealthCheck.Type.Should().Be(HealthCheckType.Http);
            retrieved.HealthCheck.Endpoint.Should().Be("/health");
            retrieved.HealthCheck.IntervalSeconds.Should().Be(15);
            retrieved.HealthCheck.ExpectedHttpStatus.Should().Be(204);
            retrieved.ExposedPorts.Should().ContainSingle();
            retrieved.ExposedPorts[0].InternalPort.Should().Be(8443);
            retrieved.ExposedPorts[0].ExternalPort.Should().Be(443);
            retrieved.ExposedPorts[0].Protocol.Should().Be(PortProtocol.Tcp);
            retrieved.ExposedPorts[0].Description.Should().Be("tls");
            retrieved.ExposedPorts[0].IsPublic.Should().BeTrue();
        }

        /// <summary>
        /// Tests that updating the health check and exposed ports persists the changes, and that clearing them
        /// reads back as no health check and an empty port list.
        /// </summary>
        [Fact]
        public async Task UpdateAsync_ShouldPersistAndClearHealthCheckAndExposedPorts()
        {
            // Arrange
            var service = CreateService("HealthUpdateService", 8086);
            await _sut.AddAsync(service);
            var initial = await _sut.GetByIdAsync(service.Id);
            initial.HealthCheck.Should().BeNull();
            initial.ExposedPorts.Should().BeEmpty();

            // Act
            service.HealthCheck = new HealthCheckConfig { Type = HealthCheckType.Tcp, Endpoint = "8086" };
            service.ExposedPorts = new List<ServicePort> { new ServicePort { InternalPort = 9000, ExternalPort = 9001 } };
            await _sut.UpdateAsync(service);
            var updated = await _sut.GetByIdAsync(service.Id);

            service.HealthCheck = null;
            service.ExposedPorts = new List<ServicePort>();
            await _sut.UpdateAsync(service);
            var cleared = await _sut.GetByIdAsync(service.Id);

            // Assert
            updated.HealthCheck.Should().NotBeNull();
            updated.HealthCheck.Type.Should().Be(HealthCheckType.Tcp);
            updated.ExposedPorts.Should().ContainSingle();
            updated.ExposedPorts[0].ExternalPort.Should().Be(9001);
            cleared.HealthCheck.Should().BeNull();
            cleared.ExposedPorts.Should().BeEmpty();
        }

        /// <summary>
        /// Tests that timestamps read back with <see cref="DateTimeKind.Utc"/> and the same ticks they were stored with.
        /// </summary>
        [Fact]
        public async Task GetByIdAsync_ShouldReturnUtcTimestamps()
        {
            // Arrange
            var service = CreateService("UtcTimestampService", 8087);
            var createdAt = DateTime.UtcNow.AddDays(-1);
            service.CreatedAt = createdAt;
            await _sut.AddAsync(service);

            // Act
            var retrieved = await _sut.GetByIdAsync(service.Id);

            // Assert
            retrieved.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
            retrieved.UpdatedAt.Kind.Should().Be(DateTimeKind.Utc);
            retrieved.CreatedAt.Ticks.Should().Be(createdAt.Ticks);
        }

        /// <summary>
        /// Tests that LIKE wildcards in the search query match literally rather than as patterns.
        /// </summary>
        [Fact]
        public async Task SearchAsync_ShouldTreatLikeWildcardsLiterally()
        {
            // Arrange
            await _sut.AddAsync(CreateService("Wild_Card One", 8088));
            await _sut.AddAsync(CreateService("WildCard Two", 8089));
            await _sut.AddAsync(CreateService("Other Service", 8090));

            // Act
            var underscoreMatches = await _sut.SearchAsync("_");
            var percentMatches = await _sut.SearchAsync("%");

            // Assert
            underscoreMatches.Should().ContainSingle();
            underscoreMatches[0].Name.Should().Be("Wild_Card One");
            percentMatches.Should().BeEmpty();
        }

        /// <summary>
        /// Tests that a database created before the health check and exposed ports columns existed is migrated
        /// in place, and that existing rows read back with default values.
        /// </summary>
        [Fact]
        public async Task InitializeDatabase_ShouldAddMissingColumnsToLegacyTable()
        {
            // Arrange: a legacy Services table without HealthCheckJson / ExposedPortsJson, holding one row.
            var legacyConnectionString = $"Data Source=file:legacydb_{Guid.NewGuid()}?mode=memory&cache=shared;Version=3;";
            using var holder = new SQLiteConnection(legacyConnectionString);
            holder.Open();
            var ticks = DateTime.UtcNow.Ticks;
            using (var create = holder.CreateCommand())
            {
                create.CommandText = @"
                    CREATE TABLE Services (
                        Id TEXT PRIMARY KEY, Name TEXT NOT NULL UNIQUE, Description TEXT, Type INTEGER,
                        ExecutablePath TEXT NOT NULL, WorkingDirectory TEXT NOT NULL, Arguments TEXT,
                        Status INTEGER, Port INTEGER, HostBinding TEXT, AutoStart INTEGER, Priority INTEGER,
                        EnvironmentVariables TEXT, CreatedAt INTEGER, UpdatedAt INTEGER, SystemdUnitName TEXT,
                        IsEnabled INTEGER);
                    INSERT INTO Services VALUES ('legacy-id', 'LegacyService', 'old', 0, '/bin/legacy', '/tmp',
                        '', 0, 8091, 'localhost', 0, 0, '', @ticks, @ticks, '', 1);";
                create.Parameters.AddWithValue("@ticks", ticks);
                create.ExecuteNonQuery();
            }

            // Act: point the repository at the legacy database and run the initializer against it.
            SetConnectionString(legacyConnectionString);
            InvokeInitializeDatabase();

            // Assert: the columns were added and the legacy row reads back with defaults.
            var columns = new List<string>();
            using (var pragma = holder.CreateCommand())
            {
                pragma.CommandText = "PRAGMA table_info(Services)";
                using var reader = pragma.ExecuteReader();
                while (reader.Read())
                    columns.Add(reader["name"].ToString()!);
            }
            columns.Should().Contain("HealthCheckJson");
            columns.Should().Contain("ExposedPortsJson");

            var legacy = await _sut.GetByIdAsync("legacy-id");
            legacy.Should().NotBeNull();
            legacy.Name.Should().Be("LegacyService");
            legacy.HealthCheck.Should().BeNull();
            legacy.ExposedPorts.Should().BeEmpty();

            legacy.HealthCheck = new HealthCheckConfig { Type = HealthCheckType.Http, Endpoint = "/ok" };
            (await _sut.UpdateAsync(legacy)).Should().BeTrue();
            var migrated = await _sut.GetByIdAsync("legacy-id");
            migrated.HealthCheck.Should().NotBeNull();
            migrated.HealthCheck.Endpoint.Should().Be("/ok");
        }

        private static ManagedService CreateService(string name, int port)
        {
            return new ManagedService
            {
                Name = name,
                Description = "Test",
                ExecutablePath = "/bin/test",
                WorkingDirectory = "/tmp",
                Port = port
            };
        }

        private void SetConnectionString(string connectionString)
        {
            var field = typeof(ServiceRepository).GetField("_connectionString", BindingFlags.NonPublic | BindingFlags.Instance);
            field?.SetValue(_sut, connectionString);
        }

        private void InvokeInitializeDatabase()
        {
            var method = typeof(ServiceRepository).GetMethod("InitializeDatabase", BindingFlags.NonPublic | BindingFlags.Instance);
            method?.Invoke(_sut, null);
        }

        /// <summary>
        /// Disposes of the test instance.
        /// </summary>
        public void Dispose()
        {
            var tempDir = Path.GetDirectoryName(_tempDbPath);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { /* Ignore */ }
            }
        }
    }
}
