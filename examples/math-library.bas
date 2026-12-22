Import Math

' Descriptive statistics and a linear regression on paired observations.
Dim distances = New Double[4]
distances[0] = 2.0
distances[1] = 4.0
distances[2] = 6.0
distances[3] = 8.0

Dim times = New List(Of Integer)()
times.Add(5)
times.Add(9)
times.Add(13)
times.Add(17)

Print "Mean " & ToStr(Math.Mean(distances))
Print "90th percentile " & ToStr(Math.Percentile(distances, 90))
Print "Population standard deviation " & ToStr(Math.PopulationStdDev(distances))

Dim fit = Math.LinearRegression(distances, times)
Print "Slope " & ToStr(fit[0])
Print "Intercept " & ToStr(fit[1])
Print "R-squared " & ToStr(fit[2])

Print "Standard normal cumulative probability at 1.96 " & ToStr(Math.NormalCdf(1.96))
Print "Ways to choose 3 items from 10 " & ToStr(Math.Combinations(10, 3))
