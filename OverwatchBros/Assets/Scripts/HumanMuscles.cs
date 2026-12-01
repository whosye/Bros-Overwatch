using UnityEngine;

// Nazvy svalu Humanoidu (HumanTrait.MuscleName) nactene jednou. Unity pri KAZDEM cteni HumanTrait.MuscleName
// vytvori nove pole se vsemi 95 nazvy - ve smycce pres svaly to bylo 95 x 95 retezcu (~1 MB a 2-3 ms na jedno
// sevreni prstu; zacatek killcamu tim stal 25-40 ms a spoustel GC). Pole se nesmi menit.
public static class HumanMuscles
{
    static string[] names;

    public static string[] Names => names ??= HumanTrait.MuscleName;
}
