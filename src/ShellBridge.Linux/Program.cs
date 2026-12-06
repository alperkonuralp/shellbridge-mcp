using ShellBridge;
using ShellBridge.Linux;

return await ShellBridgeApp.RunAsync(args, _ => new LinuxPlatform());
