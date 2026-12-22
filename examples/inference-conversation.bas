' Supply provider, base endpoint, model, credential, a history file path,
' the first prompt and a follow-up prompt on separate lines of standard input.
Import Inference

Dim provider = ReadLine()
Dim endpoint = ReadLine()
Dim model = ReadLine()
Dim token = ReadLine()
Dim historyPath = ReadLine()

Dim models = Inference.ModelsAt(provider, endpoint, token)
Print "Available models: " & ToStr(models.JsonLength())

Dim conversation = Inference.ConversationAt(provider, endpoint, model, token, "Use concise, factual answers.")
Dim stream = conversation.Stream(ReadLine())
Try
    Dim delta As String? = stream.Read()
    While delta <> Nothing
        Print delta
        delta = stream.Read()
    End While
    Print stream.Result.JsonGet("finishReason").JsonString()
Finally
    stream.Close()
End Try
WriteJson(historyPath, conversation.History)

Dim restored = Inference.RestoreConversationAt(provider, endpoint, model, token, ReadJson(historyPath))
Dim schema = ParseJson("{""type"":""object"",""properties"":{""summary"":{""type"":""string""}},""required"":[""summary""],""additionalProperties"":false}")
Dim answer = restored.AskJson(ReadLine(), schema)
Print answer.JsonGet("summary").JsonString()
WriteJson(historyPath, restored.History)
