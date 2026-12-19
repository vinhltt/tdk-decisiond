using Tdkd.Broker;
using Tdkd.Broker.Hardening;

return ProcessHardening.ApplyAtStartup(args) ?? BrokerCommandLine.Run(args, Console.Out, Console.Error);
