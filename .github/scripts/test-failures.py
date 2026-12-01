"""Writes each failed test of the TRX files under a folder as a GitHub Actions error annotation, its test's name and the
first lines of its message, so that a failure can be read from the run's annotations, which GitHub shows to anyone,
where its log needs a signed-in account with rights to the repository.

    python test-failures.py <folder>
"""
import pathlib
import sys
import xml.etree.ElementTree as ElementTree

NAMESPACE = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"


def escaped(text):
    return text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")


def escaped_property(text):
    return escaped(text).replace(":", "%3A").replace(",", "%2C")


failures = 0
for trx in sorted(pathlib.Path(sys.argv[1]).rglob("*.trx")):
    for result in ElementTree.parse(trx).getroot().iter(NAMESPACE + "UnitTestResult"):
        if result.get("outcome") != "Failed":
            continue
        failures += 1
        message = result.findtext(f"{NAMESPACE}Output/{NAMESPACE}ErrorInfo/{NAMESPACE}Message") or ""
        stack = result.findtext(f"{NAMESPACE}Output/{NAMESPACE}ErrorInfo/{NAMESPACE}StackTrace") or ""
        text = (message.strip() + "\n" + "\n".join(stack.strip().splitlines()[:6]))[:3000]
        print(f"::error title={escaped_property(result.get('testName', '?'))}::{escaped(text)}")
if failures == 0:
    print("::error title=No failed test::No test failed in the TRX files: a test host may have crashed, or a test run aborted.")
print(f"{failures} failed tests", file=sys.stderr)
