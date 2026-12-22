def string_operations():
    checksum = 0
    for i in range(1, 1501):
        id_text = str(i)
        region = str(i % 97)
        text = "item-" + id_text
        text = text + "/"
        text = text + region
        text = text + "/active"
        marker = text.find("/") + 1
        extracted = text[5 : marker - 1]
        detail = text[marker : marker + i % 3 + 1]
        tail = text[-7:]
        detail_position = text.find(detail) + 1
        checksum = checksum + len(text) + len(extracted) + detail_position + len(detail)
        if extracted == id_text:
            checksum = checksum + marker
        else:
            checksum = checksum - marker
        if detail == region:
            checksum = checksum + len(tail)
        else:
            checksum = checksum - len(tail)
    return checksum


def string_split_join():
    checksum = 0
    for i in range(1, 1501):
        number = str(i % 101)
        alternate = str(i % 17)
        text = "  North-" + number
        text = text + ",,SOUTH-"
        text = text + alternate
        text = text + ",east-"
        text = text + number
        text = text + ",  "
        trimmed = text.strip()
        parts = trimmed.split(",")
        joined = "|".join(parts)
        upper = joined.upper()
        replaced = upper.replace("SOUTH", "S")
        lower = replaced.lower()
        east_position = lower.find("|east-") + 1
        checksum = checksum + len(trimmed) + len(parts) + len(joined) + len(lower) + east_position
        if parts[1] == "" and parts[4] == "":
            checksum = checksum + 1
    return checksum
