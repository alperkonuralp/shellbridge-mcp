using ShellBridge;
using ShellBridge.Windows;

return await ShellBridgeApp.RunAsync(args, config => new WindowsPlatform(config));
