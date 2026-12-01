using ShapeEditor.Cli;

// 入口只做一件事：把命令行参数交给命令注册表（分发、帮助、退出码都在那里）。
return CommandRegistry.Run(args);
