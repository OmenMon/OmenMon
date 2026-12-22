  //\\   OmenMon: Hardware Monitoring & Control Utility
 //  \\  Copyright © 2023 Piotr Szczepański * License: GPL3
     //  https://omenmon.github.io/

using System;
using OmenMon.Library;

namespace OmenMon {

    // Host-agnostic replacement for the WinForms-era App class.
    // The core library reports errors and exit requests through
    // these hooks; the front-end (WinUI or CLI) decides how to present them.
    public static class App {

        // Called with the already-resolved error message and the exception, if any
        public static Action<string, Exception> ErrorHandler { get; set; }

        // Called before the process terminates; may be used to clean up the UI
        public static Action<Config.ExitStatus> ExitHandler { get; set; }

        // Handles an error
        public static void Error(string messageIds, Exception e = null) {
            string message;
            try {
                message = Config.GetError(messageIds, e);
            } catch {
                message = messageIds + (e != null ? ": " + e.Message : "");
            }

            if(ErrorHandler != null)
                ErrorHandler(message, e);
            else
                Console.Error.WriteLine(message);
        }

        // Terminates the application
        public static void Exit(Config.ExitStatus code = Config.ExitStatus.NoError) {
            try {
                ExitHandler?.Invoke(code);
            } catch {
            }
            Environment.Exit((int) code);
        }

    }

}
