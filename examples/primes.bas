' Calculate and display the first 500 primes, then close automatically.
Function IsPrime(candidate As Integer) As Boolean
    If candidate < 2 Then
        Return False
    End If

    Dim divisor As Integer = 2
    While divisor * divisor <= candidate
        If candidate Mod divisor = 0 Then
            Return False
        End If
        divisor = divisor + 1
    End While
    Return True
End Function

Dim programStarted = UtcNow()
Dim window = New UIWindow("GeoBasic - First 500 primes", "Native")
window.Width = 1080
window.Height = 660

Dim heading = New UIElement("Label")
heading.Text = "Calculating the first 500 prime numbers..."
window.Add(heading)

Dim rows = New UIElement[20]
For row As Integer = 0 To rows.Length - 1
    rows[row] = New UIElement("Label")
    rows[row].Height = 22
    window.Add(rows[row])
Next row

Try
    window.Show()

    Dim calculationStarted = UtcNow()
    Dim primes = New Integer[500]
    Dim count As Integer = 0
    Dim candidate As Integer = 2

    While count < primes.Length
        If IsPrime(candidate) Then
            primes[count] = candidate
            count = count + 1
        End If
        candidate = candidate + 1
    End While

    Dim calculationMs = TotalSeconds(UtcNow() - calculationStarted) * 1000
    For row As Integer = 0 To rows.Length - 1
        Dim line As String = ""
        For column As Integer = 0 To 24
            line = line & Right("    " & ToStr(primes[row * 25 + column]), 4) & "  "
        Next column
        rows[row].Text = line
        Print line
    Next row

    heading.Text = "500 prime numbers | First: 2 | Last: " & ToStr(primes[499])
    window.Refresh()
    Dim workloadMs = TotalSeconds(UtcNow() - programStarted) * 1000
    Print "Calculation (ms): " & ToStr(calculationMs)
    Print "Open, calculate and display (ms): " & ToStr(workloadMs)

    ' Allow the results to be seen, then exit without requiring input.
    Dim ignored = window.NextEvent(2)
Finally
    window.Close()
End Try
