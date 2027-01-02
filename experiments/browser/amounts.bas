Delegate Function IncludeAmount(n As Decimal) As Boolean
Dim threshold = 0.10D
Dim keep = Function(n) Captures(threshold As Decimal) As IncludeAmount
    Return n >= threshold
End Function
threshold = 0.20D
Dim amounts = New Decimal[3]
amounts[0] = 0.10D
amounts[1] = 0.20D
amounts[2] = 0.05D
Print amounts.Filter(keep).Sum()
