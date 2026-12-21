using GeoBasic.Core;

internal static class AsyncTypeTests
{
    public static void StaticChecking()
    {
        BasicEngine.Check("""
            Function ValueSender() As Integer
                Return 42
            End Function
            Function EmptySender() As Integer?
                Return Nothing
            End Function
            Sub VoidSender()
            End Sub
            Sub Complete(value As Integer?)
            End Sub
            Function CompleteWithResult(value As Double) As Integer
                Return 1
            End Function
            Interface IReceiver
                Sub Done(value As Integer?)
            End Interface
            Class Receiver Implements IReceiver
                Public Sub Done(value As Integer?)
                End Sub
                Private Sub Hidden(value As Integer?)
                End Sub
                Public Sub StartWork()
                    Async(ValueSender As Integer?, Me.Hidden)
                End Sub
            End Class
            Sub QueueValue(Of T)()
                Async(ValueSender As T, Complete)
            End Sub
            Async(ValueSender As Integer?, Complete)
            Async(EmptySender As Integer?, Complete)
            Async(VoidSender As Integer?, Complete)
            Async(ValueSender As Integer, CompleteWithResult)
            Dim receiver As IReceiver = New Receiver()
            Async(ValueSender As Integer?, receiver.Done)
            QueueValue(Of Integer?)()
            """);

        BasicEngine.Check("""
            Module Work
                Function Sender() As Integer
                    Return 8
                End Function
                Sub Handler(value As Integer?)
                End Sub
                Sub Launch()
                    Async(Sender As Integer?, Handler)
                End Sub
            End Module
            """);

        AssertError("""
            Sub Sender()
            End Sub
            Sub Handler(value As Integer)
            End Sub
            Async(Sender As Integer, Handler)
            """, "Async sender result expects Integer, but received Nothing");
        AssertError("""
            Function Sender() As Integer?
                Return Nothing
            End Function
            Sub Handler(value As Integer)
            End Sub
            Async(Sender As Integer, Handler)
            """, "Async sender result expects Integer, but received Integer?");
        AssertError("""
            Function Sender() As Integer
                Return 1
            End Function
            Sub Handler(value As Integer)
            End Sub
            Async(Sender As Integer?, Handler)
            """, "Async handler parameter expects Integer, but received Integer?");
        AssertError("""
            Function Sender(value As Integer) As Integer
                Return value
            End Function
            Sub Handler(value As Integer?)
            End Sub
            Async(Sender As Integer?, Handler)
            """, "sender must have no parameters");
        AssertError("""
            Sub Sender()
            End Sub
            Sub Handler()
            End Sub
            Async(Sender As Integer?, Handler)
            """, "handler must have exactly one parameter");
        AssertError("""
            Sub Sender()
            End Sub
            Sub Handler(value As Integer?, other As String)
            End Sub
            Async(Sender As Integer?, Handler)
            """, "handler must have exactly one parameter");
        AssertError("""
            Sub Handler(value As String)
            End Sub
            Async(ReadLine As String, Handler)
            """, "sender 'ReadLine' must name a user routine");
        AssertError("""
            Function Sender() As String
                Return "value"
            End Function
            Async(Sender As String, Print)
            """, "Expected an expression");
        AssertError("""
            Function Sender() As Integer
                Return 1
            End Function
            Sub Handler(value As Integer?)
            End Sub
            Async(Sender() As Integer?, Handler)
            """, "routine or method name without arguments");
        AssertError("""
            Function Sender() As Integer
                Return 1
            End Function
            Sub Handler(value As Integer?)
            End Sub
            Async(Sender As Integer?, Handler(1))
            """, "routine or method name without arguments");
        AssertError("""
            Class Worker
                Public Function Sender() As Integer
                    Return 1
                End Function
            End Class
            Sub Handler(value As Integer?)
            End Sub
            Dim instance = New Worker()
            Async(instance.Sender As Integer?, Handler)
            """, "standalone user routine");
        AssertError("""
            Sub Sender()
            End Sub
            Class Worker
                Private Sub Handler(value As Integer?)
                End Sub
            End Class
            Dim instance = New Worker()
            Async(Sender As Integer?, instance.Handler)
            """, "private");
        AssertError("""
            Function Sender(Of T)() As T
                Dim value As T
                Return value
            End Function
            Sub Handler(value As Integer?)
            End Sub
            Async(Sender As Integer?, Handler)
            """, "non-generic routine");
        AssertError("""
            Sub Sender()
            End Sub
            Class Worker
                Public Sub Handler(Of T)(value As T)
                End Sub
            End Class
            Dim instance = New Worker()
            Async(Sender As Integer?, instance.Handler)
            """, "non-generic routine or method");
    }

    private static void AssertError(string source, string expected)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected an Async diagnostic: {source}");
        }
        catch (BasicException error) when (error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase)) { }
    }
}
