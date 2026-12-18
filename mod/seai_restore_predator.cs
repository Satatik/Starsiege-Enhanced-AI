// Manual repair for the confirmed missing Predator in the affected HA5 save.
// No automatic execution from mission scripts. Does not replay equipment awards.
function SEAIPredatorRepair::apply(%mission)
{
   if (%mission != "ha5" && %mission != "HA5")
   {
      echo("PREDATOR REPAIR STOPPED: load your Under the Gun (HA5) briefing save.");
      return;
   }
   if ($SEAIPredatorRepair::used || isFile("seai-predator-repair-used.txt"))
   {
      echo("PREDATOR REPAIR STOPPED: already attempted. Use your repaired save, or report an unsaved attempt.");
      return;
   }
   $SEAIPredatorRepair::used = true;
   fileWrite("seai-predator-repair-used.txt", append, getDate(1), " manual HA5 repair attempted; verify console and save required");
   InventoryVehicleAdjust(-1, 41, 1);
   InventoryPilotSet(mars, 10, true);
   InventoryPilotSet(mars, 12, true);
   InventoryPilotSet(mars, 3, true);
   InventoryPilotSet(mars, 14, true);
   InventoryPilotSet(mars, 13, true);
   echo("PREDATOR REPAIR: expect Vehicle 41: 1 and Pilot 10: true below.");
   inventoryList(-1, 41);
   inventoryList(mars, 10);
   echo("If those values are correct, save to a NEW slot, then reopen the depots.");
}
SEAIPredatorRepair::apply(campaignInfo.curMission);
