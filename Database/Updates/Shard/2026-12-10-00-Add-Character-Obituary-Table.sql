CREATE TABLE IF NOT EXISTS `character_obituary` (
  `id` int unsigned NOT NULL AUTO_INCREMENT COMMENT 'Unique Id of this registry',
  `account_Id` int unsigned NOT NULL,
  `character_Id` int unsigned NOT NULL,
  `character_Name` VARCHAR(50) NOT NULL,
  `character_Level` int NOT NULL,
  `killer_Name` VARCHAR(50) NOT NULL,
  `killer_Level` int NOT NULL,
  `landblock_Id` int unsigned NOT NULL,
  `gameplay_Mode` int NOT NULL,
  `was_Pvp` tinyint(1) NOT NULL,
  `kills` int NOT NULL,
  `xp` bigint NOT NULL,
  `age` int NOT NULL,
  `time_Of_Death` datetime NOT NULL DEFAULT CURRENT_TIMESTAMP,
  `monarch_Id` int unsigned,
  PRIMARY KEY (`id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
