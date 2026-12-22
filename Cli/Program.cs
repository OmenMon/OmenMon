  //\   OmenMon: Hardware Monitoring & Control Utility
 //  \  Copyright © 2023 Piotr Szczepański * License: GPL3
     //  https://omenmon.github.io/

using System;
using OmenMon.Library;

namespace OmenMon.AppCli {

    // Console application entry point (OmenMonCli.exe)
    // Note: not named Program to avoid shadowing Hardware.Platform.Program
    public static class CliMain {

        // Exit code for an unhandled exception (not part of Config.ExitStatus)
        private const int ExitUnexpected = 255;

        public static int Main(string[] args) {

            // Route core errors and exit requests to the console
            App.ErrorHandler = (message, e) => Cli.PrintError(message, e);
            App.ExitHandler = code => { Console.Out.Flush(); Console.Error.Flush(); };

            // Release the hardware and the console when terminating
            AppDomain.CurrentDomain.ProcessExit += (sender, e) => Shutdown();

            try {

                // Initialize the configuration and hardware classes
                Config.Initialize();
                Hw.Initialize();

                // Headless task mode, as launched by the task scheduler
                if(args.Length > 0 && args[0].ToLower() == "-run") {
                    if(args.Length < 2)
                        return (int) Config.ExitStatus.ErrorTask;
                    CliOp.TaskRun(args);
                    return (int) Config.ExitStatus.NoError;
                }

                // Console mode
                Cli.Initialize();
                Cli.PrintHeader();

                if(args.Length == 0)
                    Cli.PrintUsage();
                else
                    CliOp.Loop(args);

            } catch(Exception e) {

                // Make sure errors are printed to the console from now on
                if(!Cli.IsInitialized)
                    Cli.Initialize();

                App.Error("ErrUnexpected|EXCEPTION", e);
                return ExitUnexpected;

            }

            return (int) Config.ExitStatus.NoError;

        }

        // Called when the process is about to exit
        private static void Shutdown() {

            // Close the hardware, if opened
            if(Hw.IsInitialized)
                Hw.Close();

            // Release the console, if initialized
            if(Cli.IsInitialized)
                Cli.Close();

        }

    }

}
