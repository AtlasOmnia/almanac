"""Ordinary Safari WebDriver availability check; never enables Remote Automation.
The Safari automation session is ephemeral. No URL outside disposable loopback is opened.
"""
import json
import os
from pathlib import Path
from selenium import webdriver
from selenium.webdriver.safari.service import Service

root = Path(os.environ['WEBVIEW_SAFARI_RUN']).resolve()
root.mkdir(parents=True, exist_ok=True)
driver = None
result = {'browser': 'Safari', 'not_playwright_webkit': True}
try:
    service = Service('/System/Cryptexes/App/usr/bin/safaridriver', log_output=str(root / 'safaridriver.log'))
    driver = webdriver.Safari(service=service)
    driver.get('about:blank')
    result.update(status='AVAILABLE', capabilities={k: driver.capabilities.get(k) for k in ('browserName', 'browserVersion', 'platformName')})
except Exception as exc:
    result.update(status='BLOCKED', reason=str(exc))
finally:
    if driver is not None:
        driver.quit()
    (root / 'availability.json').write_text(json.dumps(result, indent=2))
    print(json.dumps(result))
