# 1.1.0 offline regression checks
Run python tests/run.py from the source root with Python 3 and the .NET 10 SDK. It generates isolated test programs from current plugin methods. The English suite uses the embedded dictionary and 3,651 cases. The sync suite uses fake game controllers, peers and clocks with the plugin's request and snapshot handlers (22 checks). This does not run Unity, Fika transport or a real headless raid.
Build verified with SPT 5.0.1 and Fika.Core 3.0.0 only.
