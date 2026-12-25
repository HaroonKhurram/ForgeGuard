using System;
using System.Collections.Generic;

namespace Week9Lab
{
    // ================= Task01_Stack =================
    class Task01_Stack
    {
        // Insert a value on top of the stack if it is not full
        static bool Push(int[] stack, int capacity, ref int top, int value)
        {
            if (top == capacity - 1)
            {
                Console.WriteLine("Stack Overflow! Cannot push " + value);
                return false;
            }
            top++;
            stack[top] = value;
            Console.WriteLine("Pushed " + value);
            return true;
        }

        // Remove and return the top element if the stack is not empty
        static bool Pop(int[] stack, ref int top, out int value)
        {
            if (IsEmpty(top))
            {
                Console.WriteLine("Stack Underflow! Nothing to pop.");
                value = -1;
                return false;
            }
            value = stack[top];
            top--;
            return true;
        }

        // Return the top element without removing it
        static bool Peek(int[] stack, int top, out int value)
        {
            if (IsEmpty(top))
            {
                Console.WriteLine("Stack is empty. Nothing to peek.");
                value = -1;
                return false;
            }
            value = stack[top];
            return true;
        }

        static bool IsEmpty(int top)
        {
            return top == -1;
        }

        // Display elements from top to bottom
        static void Display(int[] stack, int top)
        {
            if (IsEmpty(top))
            {
                Console.WriteLine("Stack is empty.");
                return;
            }
            Console.Write("Stack (top to bottom): ");
            for (int i = top; i >= 0; i--)
            {
                Console.Write(stack[i]);
                if (i > 0) Console.Write(", ");
            }
            Console.WriteLine();
        }

        public static void Run()
        {
            const int capacity = 10;
            int[] stack = new int[capacity];
            int top = -1;
            int value;

            Console.WriteLine("=== Task 01: Stack using Array (capacity = 10) ===\n");

            Console.WriteLine("--- Push 10, 20, 30, 40, 50 ---");
            int[] items = { 10, 20, 30, 40, 50 };
            foreach (int item in items)
                Push(stack, capacity, ref top, item);
            Display(stack, top);

            Console.WriteLine("\n--- Peek ---");
            if (Peek(stack, top, out value))
                Console.WriteLine("Top element = " + value);

            Console.WriteLine("\n--- Pop twice ---");
            if (Pop(stack, ref top, out value))
                Console.WriteLine("Popped " + value);
            if (Pop(stack, ref top, out value))
                Console.WriteLine("Popped " + value);

            Console.WriteLine("\n--- Display ---");
            Display(stack, top);

            Console.WriteLine("\nIs stack empty? " + IsEmpty(top));
        }
    }

    // ================= Task02_Queue =================
    class Task02_Queue
    {
        // Insert a value at the rear of the queue if it is not full
        static bool Enqueue(int[] queue, int capacity, ref int front, ref int rear, int value)
        {
            if (rear == capacity - 1)
            {
                Console.WriteLine("Queue Overflow! Cannot enqueue " + value);
                return false;
            }
            rear++;
            queue[rear] = value;
            Console.WriteLine("Enqueued " + value);
            return true;
        }

        // Remove and return the front element if the queue is not empty
        static bool Dequeue(int[] queue, ref int front, ref int rear, out int value)
        {
            if (IsEmpty(front, rear))
            {
                Console.WriteLine("Queue Underflow! Nothing to dequeue.");
                value = -1;
                return false;
            }
            value = queue[front];
            front++;
            if (front > rear)      // queue became empty, reset the pointers
            {
                front = 0;
                rear = -1;
            }
            return true;
        }

        // Return the front element without removing it
        static bool Peek(int[] queue, int front, int rear, out int value)
        {
            if (IsEmpty(front, rear))
            {
                Console.WriteLine("Queue is empty. Nothing to peek.");
                value = -1;
                return false;
            }
            value = queue[front];
            return true;
        }

        static bool IsEmpty(int front, int rear)
        {
            return front > rear;
        }

        static void Display(int[] queue, int front, int rear)
        {
            if (IsEmpty(front, rear))
            {
                Console.WriteLine("Queue is empty.");
                return;
            }
            Console.Write("Queue (front to rear): ");
            for (int i = front; i <= rear; i++)
            {
                Console.Write(queue[i]);
                if (i < rear) Console.Write(" -> ");
            }
            Console.WriteLine();
        }

        public static void Run()
        {
            const int capacity = 10;
            int[] queue = new int[capacity];
            int front = 0, rear = -1;
            int value;

            Console.WriteLine("=== Task 02: Queue using Array (capacity = 10) ===\n");

            Console.WriteLine("--- Enqueue 10, 20, 30, 40, 50 ---");
            int[] items = { 10, 20, 30, 40, 50 };
            foreach (int item in items)
                Enqueue(queue, capacity, ref front, ref rear, item);
            Display(queue, front, rear);

            Console.WriteLine("\n--- Peek ---");
            if (Peek(queue, front, rear, out value))
                Console.WriteLine("Front element = " + value);

            Console.WriteLine("\n--- Dequeue twice ---");
            if (Dequeue(queue, ref front, ref rear, out value))
                Console.WriteLine("Dequeued " + value);
            if (Dequeue(queue, ref front, ref rear, out value))
                Console.WriteLine("Dequeued " + value);

            Console.WriteLine("\n--- Display ---");
            Display(queue, front, rear);

            Console.WriteLine("\nIs queue empty? " + IsEmpty(front, rear));
        }
    }

    // ================= Task03_MenuDriven =================
    class Task03_MenuDriven
    {
        const int Capacity = 5;

        static int[] stack = new int[Capacity];
        static int top = -1;

        static int[] queue = new int[Capacity];
        static int front = 0, rear = -1;

        // ---------------- Stack operations ----------------
        static void Push(int v)
        {
            if (top == Capacity - 1) { Console.WriteLine("Stack Overflow! Stack is full."); return; }
            stack[++top] = v;
            Console.WriteLine("Pushed " + v);
        }

        static void Pop()
        {
            if (top == -1) { Console.WriteLine("Stack Underflow! Stack is empty."); return; }
            Console.WriteLine("Popped " + stack[top--]);
        }

        static void StackPeek()
        {
            if (top == -1) { Console.WriteLine("Stack is empty."); return; }
            Console.WriteLine("Top element = " + stack[top]);
        }

        static void StackDisplay()
        {
            if (top == -1) { Console.WriteLine("Stack is empty."); return; }
            Console.Write("Stack (top to bottom): ");
            for (int i = top; i >= 0; i--) Console.Write(stack[i] + (i > 0 ? ", " : ""));
            Console.WriteLine();
        }

        // ---------------- Queue operations ----------------
        static void Enqueue(int v)
        {
            if (rear == Capacity - 1) { Console.WriteLine("Queue Overflow! Queue is full."); return; }
            queue[++rear] = v;
            Console.WriteLine("Enqueued " + v);
        }

        static void Dequeue()
        {
            if (front > rear) { Console.WriteLine("Queue Underflow! Queue is empty."); return; }
            Console.WriteLine("Dequeued " + queue[front++]);
            if (front > rear) { front = 0; rear = -1; }
        }

        static void QueuePeek()
        {
            if (front > rear) { Console.WriteLine("Queue is empty."); return; }
            Console.WriteLine("Front element = " + queue[front]);
        }

        static void QueueDisplay()
        {
            if (front > rear) { Console.WriteLine("Queue is empty."); return; }
            Console.Write("Queue (front to rear): ");
            for (int i = front; i <= rear; i++) Console.Write(queue[i] + (i < rear ? " -> " : ""));
            Console.WriteLine();
        }

        // ---------------- Menu helpers ----------------
        static int ReadInt(string prompt)
        {
            Console.Write(prompt);
            string line = Console.ReadLine();
            int n;
            if (line == null) return 0;
            Console.WriteLine(line);   // echo so the sample run is readable when input is piped
            return int.TryParse(line, out n) ? n : -1;
        }

        static void StackMenu()
        {
            int choice;
            do
            {
                Console.WriteLine("\n--- STACK MENU (capacity " + Capacity + ") ---");
                Console.WriteLine("1.Push 2.Pop 3.Peek 4.Display 5.IsEmpty 6.IsFull 7.Back");
                choice = ReadInt("Enter choice: ");
                switch (choice)
                {
                    case 1: Push(ReadInt("Enter value: ")); StackDisplay(); break;
                    case 2: Pop(); StackDisplay(); break;
                    case 3: StackPeek(); break;
                    case 4: StackDisplay(); break;
                    case 5: Console.WriteLine("Is empty? " + (top == -1)); break;
                    case 6: Console.WriteLine("Is full? " + (top == Capacity - 1)); break;
                    case 7: break;
                    default: Console.WriteLine("Invalid choice."); break;
                }
            } while (choice != 7);
        }

        static void QueueMenu()
        {
            int choice;
            do
            {
                Console.WriteLine("\n--- QUEUE MENU (capacity " + Capacity + ") ---");
                Console.WriteLine("1.Enqueue 2.Dequeue 3.Peek 4.Display 5.IsEmpty 6.IsFull 7.Back");
                choice = ReadInt("Enter choice: ");
                switch (choice)
                {
                    case 1: Enqueue(ReadInt("Enter value: ")); QueueDisplay(); break;
                    case 2: Dequeue(); QueueDisplay(); break;
                    case 3: QueuePeek(); break;
                    case 4: QueueDisplay(); break;
                    case 5: Console.WriteLine("Is empty? " + (front > rear)); break;
                    case 6: Console.WriteLine("Is full? " + (rear == Capacity - 1)); break;
                    case 7: break;
                    default: Console.WriteLine("Invalid choice."); break;
                }
            } while (choice != 7);
        }

        public static void Run()
        {
            int choice;
            Console.WriteLine("=== Task 03: Menu-Driven Stack and Queue ===");
            do
            {
                Console.WriteLine("\n===== MAIN MENU: 1.Stack 2.Queue 3.Exit =====");
                choice = ReadInt("Enter choice: ");
                switch (choice)
                {
                    case 1: StackMenu(); break;
                    case 2: QueueMenu(); break;
                    case 3: Console.WriteLine("Exiting program. Goodbye!"); break;
                    default: Console.WriteLine("Invalid choice."); break;
                }
            } while (choice != 3);
        }
    }

    // ================= Task04_Complexity =================
    class ArrayStack
    {
        private int[] data;
        private int top = -1;

        public ArrayStack(int capacity) { data = new int[capacity]; }

        // O(1)
        public bool Push(int value)
        {
            if (top == data.Length - 1) { Console.WriteLine("  Overflow: cannot push " + value); return false; }
            data[++top] = value;
            return true;
        }

        // O(1)
        public bool Pop(out int value)
        {
            if (top == -1) { Console.WriteLine("  Underflow: stack is empty"); value = -1; return false; }
            value = data[top--];
            return true;
        }

        // O(1)
        public bool Peek(out int value)
        {
            if (top == -1) { Console.WriteLine("  Underflow: stack is empty"); value = -1; return false; }
            value = data[top];
            return true;
        }

        // O(1)
        public int Size() { return top + 1; }
    }

    class ArrayQueue
    {
        private int[] data;
        private int front = 0, rear = -1;

        public ArrayQueue(int capacity) { data = new int[capacity]; }

        // O(1)
        public bool Enqueue(int value)
        {
            if (rear == data.Length - 1) { Console.WriteLine("  Overflow: cannot enqueue " + value); return false; }
            data[++rear] = value;
            return true;
        }

        // O(1)
        public bool Dequeue(out int value)
        {
            if (front > rear) { Console.WriteLine("  Underflow: queue is empty"); value = -1; return false; }
            value = data[front++];
            if (front > rear) { front = 0; rear = -1; }
            return true;
        }

        // O(1)
        public bool Peek(out int value)
        {
            if (front > rear) { Console.WriteLine("  Underflow: queue is empty"); value = -1; return false; }
            value = data[front];
            return true;
        }

        // O(1)
        public int Size() { return rear - front + 1; }
    }

    class Task04_Complexity
    {
        public static void Run()
        {
            int v;
            Console.WriteLine("=== Task 04: Time Complexity Analysis (capacity = 5) ===");

            // ---------- STACK ----------
            ArrayStack s = new ArrayStack(5);
            Console.WriteLine("\n[STACK] Operations on an EMPTY stack");
            Console.WriteLine("Size = " + s.Size());
            Console.Write("pop():"); s.Pop(out v);
            Console.Write("peek():"); s.Peek(out v);

            Console.WriteLine("\n[STACK] Push until full (6 pushes into capacity 5)");
            for (int i = 1; i <= 6; i++)
            {
                Console.WriteLine("push(" + i * 10 + ")");
                s.Push(i * 10);
                Console.WriteLine("  Size = " + s.Size());
            }

            Console.WriteLine("\n[STACK] peek, then pop until empty");
            if (s.Peek(out v)) Console.WriteLine("peek() = " + v + ", Size = " + s.Size());
            while (s.Size() > 0)
            {
                s.Pop(out v);
                Console.WriteLine("pop() = " + v + ", Size = " + s.Size());
            }
            Console.Write("pop() on empty:"); s.Pop(out v);

            // ---------- QUEUE ----------
            ArrayQueue q = new ArrayQueue(5);
            Console.WriteLine("\n[QUEUE] Operations on an EMPTY queue");
            Console.WriteLine("Size = " + q.Size());
            Console.Write("dequeue():"); q.Dequeue(out v);
            Console.Write("peek():"); q.Peek(out v);

            Console.WriteLine("\n[QUEUE] Enqueue until full (6 enqueues into capacity 5)");
            for (int i = 1; i <= 6; i++)
            {
                Console.WriteLine("enqueue(" + i * 10 + ")");
                q.Enqueue(i * 10);
                Console.WriteLine("  Size = " + q.Size());
            }

            Console.WriteLine("\n[QUEUE] peek, then dequeue until empty");
            if (q.Peek(out v)) Console.WriteLine("peek() = " + v + ", Size = " + q.Size());
            while (q.Size() > 0)
            {
                q.Dequeue(out v);
                Console.WriteLine("dequeue() = " + v + ", Size = " + q.Size());
            }
            Console.Write("dequeue() on empty:"); q.Dequeue(out v);

            Console.WriteLine("\n--- Complexity Summary ---");
            Console.WriteLine("Stack : push O(1), pop O(1), peek O(1), size O(1)");
            Console.WriteLine("Queue : enqueue O(1), dequeue O(1), peek O(1), size O(1)");
            Console.WriteLine("Space : O(n) for the backing array of n = capacity elements");
        }
    }

    // ================= Task05_Parentheses =================
    class Task05_Parentheses
    {
        static bool IsBalanced(string expression)
        {
            Stack<char> stack = new Stack<char>();

            foreach (char ch in expression)
            {
                if (ch == '(' || ch == '{' || ch == '[')
                {
                    stack.Push(ch);                 // opening bracket: push
                }
                else if (ch == ')' || ch == '}' || ch == ']')
                {
                    if (stack.Count == 0)           // closing bracket with nothing to match
                        return false;

                    char open = stack.Pop();
                    if (!IsMatchingPair(open, ch))  // wrong type of bracket
                        return false;
                }
                // any other character is ignored
            }
            return stack.Count == 0;                // leftover openings => not balanced
        }

        static bool IsMatchingPair(char open, char close)
        {
            return (open == '(' && close == ')') ||
                   (open == '{' && close == '}') ||
                   (open == '[' && close == ']');
        }

        public static void Run()
        {
            Console.WriteLine("=== Task 05: Balanced Parentheses Checker ===\n");

            string[] tests = { "{[()]}", "{[(])}", "((()))", "(()", "a + (b * [c - d])", "", "))((" };
            foreach (string t in tests)
            {
                string result = IsBalanced(t) ? "Balanced" : "Not Balanced";
                Console.WriteLine("Input: \"" + t + "\"  ->  " + result);
            }

            Console.WriteLine("\nEnter an expression to check (or press Enter to skip):");
            string line = Console.ReadLine();
            if (!string.IsNullOrEmpty(line))
                Console.WriteLine(IsBalanced(line) ? "Balanced" : "Not Balanced");
        }
    }

    // ================= Task06_TicketBooking =================
    // Circular queue so that freed slots are reused once customers are served
    class TicketQueue
    {
        private string[] data;
        private int front = 0, rear = -1, count = 0;

        public TicketQueue(int capacity) { data = new string[capacity]; }

        public bool IsEmpty() { return count == 0; }
        public bool IsFull() { return count == data.Length; }

        public void Enqueue(string customer)
        {
            if (IsFull())
            {
                Console.WriteLine("Overflow: queue is full. " + customer + " cannot join.");
                return;
            }
            rear = (rear + 1) % data.Length;
            data[rear] = customer;
            count++;
            Console.WriteLine(customer + " joined the queue.");
        }

        public void Dequeue()
        {
            if (IsEmpty())
            {
                Console.WriteLine("Underflow: no customers waiting.");
                return;
            }
            string served = data[front];
            front = (front + 1) % data.Length;
            count--;
            Console.WriteLine(served + " has been served (ticket booked).");
        }

        public void Peek()
        {
            if (IsEmpty()) { Console.WriteLine("No customer waiting."); return; }
            Console.WriteLine("Next customer: " + data[front]);
        }

        public void Display()
        {
            if (IsEmpty()) { Console.WriteLine("Waiting queue: (empty)"); return; }
            Console.Write("Waiting queue (" + count + "): ");
            for (int i = 0; i < count; i++)
            {
                Console.Write(data[(front + i) % data.Length]);
                if (i < count - 1) Console.Write(" -> ");
            }
            Console.WriteLine();
        }
    }

    class Task06_TicketBooking
    {
        public static void Run()
        {
            TicketQueue q = new TicketQueue(20);

            Console.WriteLine("=== Task 06: Ticket Booking System (capacity = 20) ===\n");

            Console.WriteLine("--- 10 Enqueue operations ---");
            string[] customers = { "Ali", "Sara", "Ahmed", "Fatima", "Usman", "Ayesha", "Bilal", "Hina", "Zain", "Maryam" };
            foreach (string c in customers)
            {
                q.Enqueue(c);
                q.Display();
            }

            Console.WriteLine("\n--- 3 Dequeue operations ---");
            for (int i = 0; i < 3; i++)
            {
                q.Dequeue();
                q.Display();
            }

            Console.WriteLine("\n--- 2 Peek operations ---");
            q.Peek(); q.Display();
            q.Peek(); q.Display();

            Console.WriteLine("\n--- Serve all remaining customers, then dequeue on an empty queue ---");
            while (!q.IsEmpty()) q.Dequeue();
            q.Display();
            q.Dequeue();
            q.Peek();

            Console.WriteLine("\n--- Overflow test: 21 customers arrive (capacity 20) ---");
            for (int i = 1; i <= 21; i++)
            {
                q.Enqueue("Customer" + i);
            }
            q.Display();
        }
    }

    // ================= MAIN MENU =================
    class Program
    {
        static void Main(string[] args)
        {
            int choice;
            do
            {
                Console.WriteLine("\n########## Week 9 Lab: Stack & Queue ##########");
                Console.WriteLine("1. Task 01 - Stack");
                Console.WriteLine("2. Task 02 - Queue");
                Console.WriteLine("3. Task 03 - Menu-Driven Stack and Queue");
                Console.WriteLine("4. Task 04 - Time Complexity Analysis");
                Console.WriteLine("5. Task 05 - Balanced Parentheses Checker");
                Console.WriteLine("6. Task 06 - Ticket Booking System");
                Console.WriteLine("0. Exit");
                Console.Write("Select task: ");
                if (!int.TryParse(Console.ReadLine(), out choice)) choice = -1;
                Console.WriteLine();

                switch (choice)
                {
                    case 1: Task01_Stack.Run(); break;
                    case 2: Task02_Queue.Run(); break;
                    case 3: Task03_MenuDriven.Run(); break;
                    case 4: Task04_Complexity.Run(); break;
                    case 5: Task05_Parentheses.Run(); break;
                    case 6: Task06_TicketBooking.Run(); break;
                    case 0: Console.WriteLine("Goodbye!"); break;
                    default: Console.WriteLine("Invalid choice."); break;
                }

                if (choice >= 1 && choice <= 6)
                {
                    Console.WriteLine("\nPress Enter to return to the main menu...");
                    Console.ReadLine();
                }
            } while (choice != 0);
        }
    }
}
