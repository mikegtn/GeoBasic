' Read the provider, API base endpoint, model, credential and prompt as separate lines.
' Examples of providers include OpenAIResponses, OpenAI, Anthropic, Gemini and Ollama.
Import Inference

Dim provider = ReadLine()
Dim endpoint = ReadLine()
Dim model = ReadLine()
Dim token = ReadLine()
Dim prompt = ReadLine()
Print Inference.QueryAt(provider, endpoint, model, token, prompt)
