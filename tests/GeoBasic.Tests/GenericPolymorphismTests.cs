using GeoBasic.Core;

internal static class GenericPolymorphismTests
{
    public static void DispatchAndModules()
    {
        const string module = """
            Module Fleet
                Interface IProvider(Of T)
                    Function GetValue() As T
                    Function ConvertValue(Of U As Structure)(value As U) As U
                End Interface
                Interface IExtended(Of T) Inherits IProvider(Of T)
                    Function Extra() As String
                End Interface
                Abstract Class BaseProvider(Of T) Implements IProvider(Of T)
                    Public Abstract Function GetValue() As T
                    Public Abstract Function ConvertValue(Of U As Structure)(value As U) As U
                    Public Overridable Function Trace(Of U)(value As U) As U
                        Print "base trace"
                        Return value
                    End Function
                End Class
                Class Train Inherits BaseProvider(Of String) Implements IExtended(Of String)
                    Public Overrides Function GetValue() As String
                        Return "train"
                    End Function
                    Public Overrides Function ConvertValue(Of V As Structure)(value As V) As V
                        Print "train conversion"
                        Return value
                    End Function
                    Public Overrides Function Trace(Of V)(value As V) As V
                        Print "train trace"
                        Return MyBase.Trace(value)
                    End Function
                    Public Function Extra() As String
                        Return "extra"
                    End Function
                End Class
                Class Bus Implements IProvider(Of String)
                    Public Function GetValue() As String
                        Return "bus"
                    End Function
                    Public Function ConvertValue(Of W As Structure)(value As W) As W
                        Print "bus conversion"
                        Return value
                    End Function
                End Class
            End Module
            """;
        const string entry = """
            Import Fleet
            Dim baseProvider As Fleet.BaseProvider(Of String) = New Fleet.Train()
            Dim extended As Fleet.IExtended(Of String) = New Fleet.Train()
            Dim providers = New Fleet.IProvider(Of String)[2]
            providers[0] = baseProvider
            providers[1] = New Fleet.Bus()
            For Each provider In providers
                Print provider.GetValue()
                Print provider.ConvertValue(42)
            Next provider
            Print baseProvider.Trace("done")
            Print extended.Extra()
            Print extended.ConvertValue(Of Boolean)(True)
            """;
        const string expected = "train\ntrain conversion\n42\nbus\nbus conversion\n42\ntrain trace\nbase trace\ndone\nextra\ntrain conversion\nTrue\n";
        var directory = Directory.CreateTempSubdirectory("geobasic-polymorphism-");
        try
        {
            string modulePath = Path.Combine(directory.FullName, "Fleet.bas");
            string moduleCompiled = Path.ChangeExtension(modulePath, ".blc");
            string entryPath = Path.Combine(directory.FullName, "main.bas");
            string entryCompiled = Path.ChangeExtension(entryPath, ".blc");
            File.WriteAllText(modulePath, module);
            File.WriteAllText(entryPath, entry);
            Require(Run(entryPath) == expected, "Source generic interface dispatch differed.");
            BasicEngine.CompileFile(modulePath, moduleCompiled);
            File.Delete(modulePath);
            Require(Run(entryPath) == expected, "Source-less compiled module dispatch differed.");
            BasicEngine.CompileFile(entryPath, entryCompiled);
            File.Delete(moduleCompiled);
            File.Delete(entryPath);
            Require(Run(entryCompiled) == expected, "Standalone bytecode dispatch differed.");
        }
        finally { directory.Delete(recursive: true); }
    }

    public static void ContractValidation()
    {
        string[] invalid =
        [
            """
            Interface Box(Of T)
                Function Transform(Of U)(value As U) As U
            End Interface
            Class Concrete Implements Box(Of Integer)
            End Class
            """,
            """
            Abstract Class Base
                Public Abstract Function Convert(Of T)(value As T) As T
            End Class
            Class Concrete Inherits Base
            End Class
            """,
            """
            Class Base
                Public Overridable Function Convert(Of T As Structure)(value As T) As T
                    Return value
                End Function
            End Class
            Class Concrete Inherits Base
                Public Overrides Function Convert(Of U As Class)(value As U) As U
                    Return value
                End Function
            End Class
            """,
            """
            Interface GenericContract(Of T)
                Function Convert(Of U)(value As U) As U
            End Interface
            Class Incomplete(Of T) Implements GenericContract(Of T)
            End Class
            """,
            """
            Interface IData(Of T)
                Function GetValue() As T
            End Interface
            Class Concrete Implements IData(Of String)
                Public Function GetValue() As Integer
                    Return 42
                End Function
            End Class
            """
        ];
        foreach (string source in invalid)
        {
            try
            {
                BasicEngine.Check(source);
                throw new InvalidOperationException("Expected invalid generic contract to be rejected.");
            }
            catch (BasicException) { }
        }
    }

    private static string Run(string path)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        return output.ToString().Replace("\r\n", "\n");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
