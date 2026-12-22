"""Calculate and display the first 500 primes, then close automatically."""

import sys
from time import perf_counter


def is_prime(candidate: int) -> bool:
    if candidate < 2:
        return False

    divisor = 2
    while divisor * divisor <= candidate:
        if candidate % divisor == 0:
            return False
        divisor += 1
    return True


def calculate_primes() -> list[int]:
    primes = [0] * 500
    count = 0
    candidate = 2

    while count < len(primes):
        if is_prime(candidate):
            primes[count] = candidate
            count += 1
        candidate += 1

    return primes


def benchmark() -> None:
    for _ in range(10):
        calculate_primes()

    started = perf_counter()
    checksum = 0
    for _ in range(300):
        checksum += calculate_primes()[-1]
    mean_ms = (perf_counter() - started) * 1000 / 300

    print(checksum)
    print(mean_ms)


def main() -> None:
    import tkinter as tk

    program_started = perf_counter()
    window = tk.Tk()
    window.title("Python - First 500 primes")
    window.geometry("1080x660")
    window.protocol("WM_DELETE_WINDOW", window.quit)

    try:
        heading = tk.Label(window, text="Calculating the first 500 prime numbers...", anchor="w")
        heading.pack(fill="x", padx=12, pady=(12, 8))

        rows = []
        for row in range(20):
            label = tk.Label(window, anchor="w")
            label.pack(fill="x", padx=12, pady=2)
            rows.append(label)

        window.update()

        calculation_started = perf_counter()
        primes = calculate_primes()

        calculation_ms = (perf_counter() - calculation_started) * 1000

        for row in range(len(rows)):
            line = ""
            for column in range(25):
                line += f"{primes[row * 25 + column]:4d}  "
            rows[row].configure(text=line)
            print(line)

        heading.configure(text=f"500 prime numbers | First: 2 | Last: {primes[499]}")
        window.update()
        sys.stdout.flush()
        workload_ms = (perf_counter() - program_started) * 1000
        print(f"Calculation (ms): {calculation_ms}")
        print(f"Open, calculate and display (ms): {workload_ms}", flush=True)

        window.after(2000, window.quit)
        window.mainloop()
    finally:
        window.destroy()


if __name__ == "__main__":
    if sys.argv[1:] == ["--benchmark"]:
        benchmark()
    else:
        main()
