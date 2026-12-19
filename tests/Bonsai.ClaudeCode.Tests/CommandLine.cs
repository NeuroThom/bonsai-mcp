using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Bonsai.ClaudeCode.Tests
{
    /// <summary>
    /// Splits a command line into arguments the way Windows splits it for a program, so the tests
    /// check what the program receives rather than the text of the line.
    /// </summary>
    static class CommandLine
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        public static string[] Split(string commandLine)
        {
            int count;
            var argv = CommandLineToArgvW(commandLine, out count);
            if (argv == IntPtr.Zero)
            {
                throw new Win32Exception();
            }

            try
            {
                var arguments = new string[count];
                for (int i = 0; i < count; i++)
                {
                    arguments[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                }

                return arguments;
            }
            finally
            {
                LocalFree(argv);
            }
        }
    }
}
