Import Contracts
Import Vehicles
Import "Reporting.bas"

Dim fleet = New Contracts.IRailVehicle[2]
fleet[0] = New Vehicles.MultipleUnit("Three-car unit", 3)
fleet[1] = New Vehicles.LocomotiveHauled("Excursion train", 480)
Reporting.PrintFleet(fleet)
Print "Fleet capacity: " & ToStr(Reporting.FleetCapacity(fleet))
