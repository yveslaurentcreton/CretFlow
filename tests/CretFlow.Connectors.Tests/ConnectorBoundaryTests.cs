namespace CretFlow.Connectors.Tests;

public sealed class ConnectorBoundaryTests
{
    private const string ContractsProjectName = "CretFlow.Connectors";

    [Fact]
    public void ConnectorProjects_ProjectReferences_ReferenceOnlyTheContracts()
    {
        // Arrange
        var connectors = SourceProject.LoadStartingWith($"{ContractsProjectName}.");

        // Act
        var violations = connectors
            .SelectMany(connector => connector.ProjectReferences
                .Where(reference => reference != ContractsProjectName)
                .Select(reference => $"{connector.Name} references {reference}"))
            .ToList();

        // Assert
        Assert.Contains(connectors, connector => connector.Name == "CretFlow.Connectors.Microsoft365");
        Assert.Contains(connectors, connector => connector.Name == "CretFlow.Connectors.Google");
        Assert.Contains(connectors, connector => connector.Name == "CretFlow.Connectors.Demo");
        Assert.Empty(violations);
    }

    [Fact]
    public void ContractsProject_References_OnlyTheBaseLibraries()
    {
        // Act
        var contracts = SourceProject.Load(ContractsProjectName);

        // Assert
        Assert.Equal("Microsoft.NET.Sdk", contracts.Sdk);
        Assert.Empty(contracts.ProjectReferences);
        Assert.Empty(contracts.PackageReferences);
        Assert.Empty(contracts.FrameworkReferences);
    }
}
