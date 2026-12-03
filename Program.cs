using System;
using System.Collections.Generic;

// https://raw.githubusercontent.com/sujithps/Dictionary/refs/heads/master/Oxford%20English%20Dictionary.txt

namespace HIVE;

class Program
{
    static void Main()
    {
        var tokenizer = new Tokenizer();
    
        // A complex "real-world" string case
        var input = @"User: 'Admin_01', Status: 200 OK. 
                    Balance: $1,250.50. Check link: https://api.com/v1?id=5";
        
        Console.WriteLine("Original Text:");
        Console.WriteLine(input);
        Console.WriteLine(new string('-', 30));
        Console.WriteLine("Tokens Produced:");

        var count = 0;
        foreach (var token in tokenizer.Tokenize(input))
        {
            count++;
            // Using padding to make the print out look like a clean table
            Console.WriteLine($"{count:D3} | {token}");
        }
    }
}
