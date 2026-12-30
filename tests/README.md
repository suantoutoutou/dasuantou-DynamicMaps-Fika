# 1.2.0 regression checks

Run from the source directory with the .NET 10 SDK and Python 3. Use the Assets folder from the full player ZIP.

    dotnet build -c Release -p:GameDir="E:\tkf"
    python tests/api.py "E:\tkf\BepInEx\plugins\Suantou.DynamicMaps\Assets"
    python tests/load.py
    python tests/run.py

The API test compiles the real public contract, adapter example, bridge and extracted map parsing code against stub Unity UI types. It checks projections, floors, contexts, queue cancellation, markers, travel points and repeated view changes. The load test extracts the map update, hide and rule registration code, mocking host and UI dependencies. These do not run the game, graphics pipeline or transport. Build the example with -p:MapDll pointing to the absolute compiled DLL path and -p:GameDir pointing to the game root.

    python tests/hierarchy.py
    python tests/train_font.py
