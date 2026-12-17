using Tdkd.Broker;
using Tdkd.Broker.Hardening;

ProcessHardening.ApplyAtStartup();
return BrokerCommandLine.Run(args, Console.Out, Console.Error);
