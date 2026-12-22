def integer_arithmetic():
    state = 7
    total = 0
    for i in range(10000):
        state = (state * 17 + i) % 65521
        total += state
    return total
