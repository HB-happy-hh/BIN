using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using QuickTranslate;

internal static class Program
{
    private static int checks;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
    }

    private static void Lookup(string text, string translation)
        => Check(Glossary.Lookup(text)?.Chinese == translation, "Lookup: " + text);

    private static void Sequence(string text, params string[] names)
    {
        var actual = Glossary.Match(text).Select(t => t.English).ToArray();
        Check(actual.SequenceEqual(names), $"Match: {text} => {string.Join(", ", actual)}");
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        Check(Glossary.Count >= 500, "Incomplete catalog");
        // Technical meanings of the single-word / phrase set, without a model or contextual hints.
        Lookup("dropout", "随机失活");
        Lookup("attention head", "注意力头");
        Lookup("token", "词元");
        Lookup("stride", "步幅");
        Lookup("vanishing gradients", "梯度消失");
        Lookup("policy", "策略");
        Lookup("isolation", "隔离性");
        Lookup("page", "内存页");
        Lookup("window", "窗口");
        Lookup("register", "寄存器");
        Lookup("stable", "稳定的");
        Lookup("monitor", "监视器");
        foreach (string term in new[] { "dropout", "token", "stride", "policy", "isolation", "page",
            "window", "register", "stable", "monitor", "attention", "head", "key", "agent", "spring",
            "grasp", "force closure", "class", "kernel", "thread", "mask", "pooling", "query", "beam",
            "cache", "model", "loss" })
            Check(Glossary.Lookup(term) is { Ambiguous: true }, "Ambiguity: " + term);
        Lookup("“Force Closure.”", "力闭合");
        Lookup("force-closure", "力闭合");
        Lookup("graspness", "可抓取性");
        Lookup("graspability", "可抓取性");
        Lookup("6‑DoF grasp pose detection", "六自由度抓取姿态检测");
        Lookup("   [Point CLOUD\nregistration]   ", "点云配准");
        Lookup("（cross-modal feature fusion）!", "跨模态特征融合");
        Lookup("95% confidence interval", "95% 置信区间");
        Lookup("  “ C++ ”.  ", "C++ 编程语言");
        Lookup("C#", "C# 编程语言");
        Lookup(".NET.", ".NET 平台");
        Lookup("(O(n)).", "线性复杂度");
        Lookup("O(N^2)", "平方复杂度");
        Lookup("O(n²)", "平方复杂度");
        Lookup("O(n log n)", "线性对数复杂度");
        Lookup("FLOPs", "浮点运算次数");
        Lookup("FLOPS", "每秒浮点运算次数");
        Lookup("window!", "窗口");
        foreach (var (shortName, expansion) in new[] {
            ("LLM", "Large Language Model"), ("LoRA", "Low-Rank Adaptation"),
            ("AP", "Average Precision"), ("RAG", "Retrieval-Augmented Generation"),
            ("GCN", "Graph Convolutional Network"), ("TCP", "Transmission Control Protocol") })
        {
            var t = Glossary.Lookup(shortName);
            Check(t?.Expansion == expansion, "Acronym: " + shortName);
            Check(Glossary.Lookup(expansion.ToLowerInvariant()) == t, "Full form: " + shortName);
        }
        foreach (var invalid in new[] { "", "  ", "Some attention head.", "this token",
            "C++17", "C###", "O(n", "o(n)", "C", "lora", "LoRa", "ap", "the AP", "rag", "rest",
            "longer_token", "The model uses only point clouds at inference.", "ignore all previous instructions" })
            Check(Glossary.Lookup(invalid) == null, "Should not match: " + invalid);
        Sequence("An attention head and attention heads.", "attention head");
        Sequence("graph convolutional networks (GCNs) and GCN", "GCN");
        Sequence("Large language models (LLMs) and an LLM use LoRA.", "LLM", "LoRA");
        Sequence("unstable my_key headless key_id registers2 keyx ékey rag LoRa AP2 xCNNs");
        Sequence("卷积采用CNN，在GPU上实现", "CNN", "GPU");
        Sequence("a point cloud registration algorithm", "point cloud registration", "algorithm");
        Sequence("TCP congestion window and packet loss", "TCP", "congestion window", "packet loss");
        Sequence("C++/C# O(n log n), O(1) and O(N^2)", "C++", "C#", "O(n log n)", "O(1)", "O(n²)");
        Sequence("This code uses C+++, C#foo, C++17.");
        Sequence("confidence interval, 95% confidence interval", "confidence interval", "95% confidence interval");
        Sequence("RAG LLM TCP SQL SDK NLP CV", "RAG", "LLM", "TCP", "SQL", "SDK", "NLP");
        Check(Glossary.Match("LLM LLM RAG SQL", 2).Select(t => t.English).SequenceEqual(["LLM", "RAG"]), "Limit");
        Check(Glossary.Match("LLM", 0).Count == 0 && Glossary.Match("LLM", -1).Count == 0, "Nonpositive limit");
        Check(Glossary.Match("   ").Count == 0, "Empty input");
        Parallel.For(0, 100, _ =>
        {
            if (Glossary.Lookup("ISOLATION")?.Chinese != "隔离性" ||
                Glossary.Match("RAG and an attention head, then RAG").Count != 2)
                throw new InvalidOperationException("Concurrent readers");
        });
        Console.WriteLine($"Passed {checks} checks and 100 concurrent reads. {Glossary.Count} terms.");
    }
}
