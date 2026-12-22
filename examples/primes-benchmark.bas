' Warmed CPU benchmark. Prints the checksum (1071300) and mean milliseconds per calculation.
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

Function Calculate() As Integer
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
    Return primes[499]
End Function

Dim checksum As Integer = 0
For warmup As Integer = 1 To 10
    checksum = Calculate()
Next warmup
Dim started = UtcNow()
checksum = 0
For iteration As Integer = 1 To 300
    checksum = checksum + Calculate()
Next iteration
Print checksum
Print TotalSeconds(UtcNow() - started) * 1000 / 300
