namespace OllamaMonitor; internal static class ProxyOperationGate { internal static SemaphoreSlim Instance { get; } = new(1,1); }
