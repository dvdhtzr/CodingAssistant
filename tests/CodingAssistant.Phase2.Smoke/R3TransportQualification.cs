using System.Text.Json;
using CodingAssistant.Api;

internal static partial class R3RecheckQualification
{
    private static int TransportSelfTest()
    {
        int checks=0;
        void Check(bool value,string label)
        {if(!value)throw new InvalidOperationException("R3 transport self-test: "+label);checks++;}
        const string payload="""{"done_reason":"stop","prompt_eval_count":12,"eval_count":7,"load_duration":1000,"total_duration":2000,"eval_duration":500,"message":{"content":"private-output","thinking":"private-reasoning"}}""";
        var m=LocalMafChatClient.ReadQualificationMetadata(payload);
        Check(m.DoneReason=="stop"&&m.PromptTokens==12&&m.CompletionTokens==7,"completion and token counts");
        Check(m.LoadDurationNs==1000&&m.TotalDurationNs==2000&&m.EvalDurationNs==500,"duration counts");
        var serialized=JsonSerializer.Serialize(m);
        Check(!serialized.Contains("private-output")&&!serialized.Contains("private-reasoning"),"no response text");
        Check(LocalMafChatClient.ReadQualificationMetadata("{").DoneReason is null,"invalid JSON safe");
        Check(LocalMafChatClient.ReadQualificationMetadata("[]").PromptTokens is null,"nonobject safe");
        Check(LocalMafChatClient.ReadQualificationMetadata("""{"done_reason":"untrusted-text","eval_count":-1}""") is
            {DoneReason:"other",CompletionTokens:null},"safe bounded metadata");
        Check(LocalMafChatClient.ReadQualificationMetadata("""{"done_reason":"length"}""").DoneReason=="length","truncation metadata");
        var counted=new CountingFactory(new Phase5FakeMafFactory());
        Check(counted.Calls==0&&counted.Transport.Count==0,"no synthetic sends");
        using var actual=new LocalMafChatClient("qwen3.5:9b",MafAgentPurpose.Interview);
        Check(actual.QualificationObserver is null,"normal client no observer");
        using var diagnostic=new LocalMafChatClientFactory().CreateForQualification("qwen3.5:9b",MafAgentPurpose.Interview,counted.Transport.Add);
        Check(diagnostic is LocalMafChatClient {QualificationObserver:not null}&&counted.Transport.Count==0,"observer attached without sending");
        Console.WriteLine($"R3_TRANSPORT_HARNESS_MODEL_FREE_PASS | {checks} checks");return 0;
    }
}
