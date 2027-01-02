' Exercise a loop over an array and keep an Integer above the JS safe range.
Dim terms As Integer[] = New Integer[3]
terms[0] = 9007199254740992
terms[1] = 3
terms[2] = -2

Dim total As Integer = 0
For Each term In terms
    total += term
Next term
Print total
