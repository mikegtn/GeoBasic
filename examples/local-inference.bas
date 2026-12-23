' Requires the optional Foundry Local SDK. See the Inference section in README.md.
' Model download is explicit. Use LocalModels to inspect compatible variants first.
Import Inference

Print "Available execution providers:"
Print JsonText(Inference.LocalHardware())
Print "Available local model variants:"
Print JsonText(Inference.LocalModels())

Print "Enter a model alias:"
Dim model = ReadLine()
Print "Enter Auto, CPU, GPU or NPU:"
Dim device = ReadLine()
Print "Download or reuse this model variant (Y/N)?"
If UCase(ReadLine()) = "Y" Then
    Print JsonText(Inference.LocalDownload(model, device))
End If

Print "Enter a prompt:"
Dim messages = JsonAppend(ParseJson("[]"), JsonSet(JsonSet(ParseJson("{}"), "role", JsonFromString("user")), "content", JsonFromString(ReadLine())))
Dim answer = Inference.LocalChat(model, messages, device, 100)
Print answer.JsonGet("text").JsonString()
Print JsonText(answer.JsonGet("local"))
