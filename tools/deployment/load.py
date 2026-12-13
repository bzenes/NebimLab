import argparse
import math
import statistics
import time
from concurrent.futures import ThreadPoolExecutor
from urllib.request import urlopen


def request(url):
    start = time.perf_counter()
    with urlopen(url, timeout=5) as response:
        response.read()
        if response.status != 200:
            raise RuntimeError(f"Unexpected HTTP status {response.status}")
    return (time.perf_counter() - start) * 1000


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("url")
    parser.add_argument("--requests", type=int, default=100)
    parser.add_argument("--concurrency", type=int, default=8)
    args = parser.parse_args()
    if args.requests < 1 or args.concurrency < 1:
        parser.error("requests and concurrency must be positive")

    start = time.perf_counter()
    with ThreadPoolExecutor(max_workers=args.concurrency) as pool:
        results = sorted(pool.map(request, [args.url] * args.requests))
    elapsed = time.perf_counter() - start
    p95 = results[math.ceil(len(results) * 0.95) - 1]
    print(f"{len(results)} successful requests, {len(results) / elapsed:.1f} req/s, "
          f"p50 {statistics.median(results):.2f} ms, p95 {p95:.2f} ms")


if __name__ == "__main__":
    main()
