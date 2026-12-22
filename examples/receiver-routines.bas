' Receiver-style calls to the standard library.
Dim station = "Bath Spa"
Print station.Len()
Print station.UCase()

Dim words = station.Split(" ")
Dim extended = words.Append("Station")
Print words[0]
Print extended.Join(" ")

Dim delays = New Integer[2]
delays[0] = 5
delays[1] = 8
Print delays[delays.Length - 1]
Print delays.Append(3).Sum()

Dim departure = MakeDate(2026, 12, 21)
Print departure.Year()
