using System.Text.Json;
using GeoBasic.Core;

internal static class CompiledSymbolTests
{
    public static void ModuleDeclarations()
    {
        string directory = Directory.CreateTempSubdirectory("basic-symbols-").FullName;
        try
        {
            var contracts = Path.Combine(directory, "Contracts.bas");
            var contractsArtifact = Path.ChangeExtension(contracts, ".blc");
            File.WriteAllText(contracts, """
                Module Contracts
                    Interface INamed
                        ReadOnly Property Name As String
                    End Interface
                End Module
                """);
            BasicEngine.CompileFile(contracts, contractsArtifact);
            File.Delete(contracts);

            var vehicles = Path.Combine(directory, "Vehicles.bas");
            var artifact = Path.ChangeExtension(vehicles, ".blc");
            File.WriteAllText(vehicles, """
                Module Vehicles
                    Import "Contracts.blc"
                    Const Seating = 36 * 2
                    Const Fare As Double = Seating / 16
                    Const Greeting = "Say ""hi"" now"
                    Type Details
                        Seats As Integer
                    End Type
                    Enum Status
                        Scheduled = 1
                        Delayed = 9223372036854775807
                    End Enum
                    Interface IVehicle Inherits Contracts.INamed
                        Function Seats() As Integer
                    End Interface
                    Abstract Class Vehicle Implements IVehicle
                        Protected label As String
                        Public ReadOnly Property Name As String
                            Get
                                Return Me.label
                            End Get
                        End Property
                        Public Abstract Function Seats() As Integer
                    End Class
                    Class Train Inherits Vehicle
                        Private info As Details
                        Public Sub New(name As String)
                            Me.label = name
                        End Sub
                        Public Overrides Function Seats() As Integer
                            Return Me.info.Seats
                        End Function
                    End Class
                    Function Make(name As String) As Vehicle
                        Return New Train(name)
                    End Function
                End Module
                """);
            BasicEngine.CompileFile(vehicles, artifact);
            File.Delete(vehicles);

            using var output = new StringWriter();
            BasicEngine.WriteSymbols(artifact, output);
            using var json = JsonDocument.Parse(output.ToString());
            var doc = json.RootElement;
            Equal(doc.GetProperty("name").GetString(), "Vehicles");
            Equal(doc.GetProperty("fileName").GetString(), artifact);
            Equal(doc.GetProperty("imports")[0].GetProperty("path").GetString(), "Contracts.blc");
            Equal(doc.GetProperty("scopes").GetArrayLength(), 0);
            Equal(doc.GetProperty("variables").GetArrayLength(), 0);

            var declarations = doc.GetProperty("declarations");
            var make = Named(declarations, "Make");
            Equal(make.GetProperty("kind").GetString(), "routine");
            Equal(make.GetProperty("type").GetString(), "Vehicle");
            Equal(make.GetProperty("parameters")[0].GetString(), "name As String");

            var fare = Named(declarations, "Fare");
            Equal(fare.GetProperty("kind").GetString(), "constant");
            Equal(fare.GetProperty("type").GetString(), "Double");
            Equal(fare.GetProperty("value").GetString(), "4.5");
            Equal(Named(declarations, "Seating").GetProperty("type").GetString(), "Integer");
            Equal(Named(declarations, "Greeting").GetProperty("value").GetString(), "\"Say \"\"hi\"\" now\"");

            var details = Named(declarations, "Details");
            Equal(details.GetProperty("kind").GetString(), "type");
            Equal(Named(details.GetProperty("members"), "Seats").GetProperty("type").GetString(), "Integer");
            var status = Named(declarations, "Status");
            Equal(Named(status.GetProperty("members"), "Delayed").GetProperty("value").GetString(), "9223372036854775807");
            var contract = Named(declarations, "IVehicle");
            Equal(contract.GetProperty("bases")[0].GetString(), "Contracts.INamed");
            var vehicle = Named(declarations, "Vehicle");
            Equal(vehicle.GetProperty("abstract").GetBoolean(), true);
            Equal(Named(vehicle.GetProperty("members"), "Name").GetProperty("readOnly").GetBoolean(), true);
            Equal(Named(vehicle.GetProperty("members"), "label").GetProperty("access").GetString(), "protected");
            var train = Named(declarations, "Train");
            Equal(train.GetProperty("bases")[0].GetString(), "Vehicle");
            Equal(Named(train.GetProperty("members"), "New").GetProperty("parameters")[0].GetString(), "name As String");
            Equal(Named(train.GetProperty("members"), "info").GetProperty("access").GetString(), "private");
            Equal(train.GetProperty("line").GetInt32(), 24);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static void InvalidArtifact()
    {
        string directory = Directory.CreateTempSubdirectory("basic-symbols-").FullName;
        try
        {
            var source = Path.Combine(directory, "main.bas");
            var artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, "Print 4");
            BasicEngine.CompileFile(source, artifact);
            Reject(artifact, "module");
            var bytes = File.ReadAllBytes(artifact);
            bytes[^1] ^= 1;
            File.WriteAllBytes(artifact, bytes);
            Reject(artifact, "checksum");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonElement Named(JsonElement array, string name) =>
        array.EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);

    private static void Equal<T>(T actual, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }

    private static void Reject(string path, string diagnostic)
    {
        using var output = new StringWriter();
        try
        {
            BasicEngine.WriteSymbols(path, output);
            throw new InvalidOperationException("Expected the symbols command to reject this artifact.");
        }
        catch (BasicException ex) when (ex.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase))
        {
            Equal(output.ToString(), "");
        }
    }
}
